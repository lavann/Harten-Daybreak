using System;
using System.Buffers.Binary;
using System.Text;

namespace Daybreak;

// Shell_NotifyIconW uses a packed, 32-bit-handle representation even when
// both programs are 64-bit. Treat the compatibility packet as untrusted.
// No pointers, command lines, balloon bodies or shell objects are retained.
internal readonly record struct TrayPacket(uint Operation, nint Owner, uint Id, uint Flags, uint Callback,
    nint Icon, string Tip, bool? Hidden, uint Version, Guid Guid)
{
    internal const int Size = 964;
    internal bool HasCallback => (Flags & 1) != 0;
    internal bool HasIcon => (Flags & 2) != 0;
    internal bool HasTip => (Flags & 4) != 0;
    internal bool HasBalloon { get; private init; }

    internal static bool TryRead(ReadOnlySpan<byte> bytes, out TrayPacket packet)
    {
        packet = default;
        // Older Unicode clients can send the 32-bit V1, V2 or V3 layout.
        // Only accept a shorter packet if its declared size exactly matches
        // the payload. Never extend a missing state, GUID or version field.
        if (bytes.Length < 160 || bytes.Length > 4096) return false;
        uint size = UInt(bytes, 8);
        if (bytes.Length < Size && (size is not (152 or 936 or 952) || bytes.Length != size + 8)) return false;
        uint operation = UInt(bytes, 4), flags = UInt(bytes, 20);
        if (operation > 4 || size < 88 || size > 4096) return false;
        bool compact = size is 152 or 168;
        if ((compact && ((flags & 8) != 0 || operation == 4)) ||
            ((flags & 0x20) != 0 && size < 952)) return false;
        nint owner = unchecked((int)UInt(bytes, 12));
        var guid = (flags & 0x20) == 0 ? Guid.Empty : new Guid(bytes.Slice(944, 16));
        if (owner == 0 && (operation == 0 || guid == Guid.Empty)) return false;
        bool? hidden = (flags & 8) != 0 && (UInt(bytes, 292) & 1) != 0 ? (UInt(bytes, 288) & 1) != 0 : null;
        string tip = "";
        if ((flags & 4) != 0)
        {
            tip = Encoding.Unicode.GetString(bytes.Slice(32, compact ? 128 : 256));
            int nul = tip.IndexOf('\0');
            if (nul >= 0) tip = tip[..nul];
            tip = tip.ReplaceLineEndings(" ").Trim();
        }
        packet = new(operation, owner, UInt(bytes, 16), flags, UInt(bytes, 24),
            unchecked((int)UInt(bytes, 28)), tip, hidden, operation == 4 ? UInt(bytes, 808) : 0, guid)
        {
            // NIF_INFO with empty szInfo cancels a balloon. Read only its
            // first code unit so untrusted notification text never reaches UI.
            HasBalloon = operation <= 1 && size >= 936 && (flags & 16) != 0 &&
                BinaryPrimitives.ReadUInt16LittleEndian(bytes[296..]) != 0
        };
        return true;
    }

    internal static uint UInt(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    internal static nint Pack(int lo, int hi) => unchecked((lo & 0xffff) | (hi << 16));

    internal static (nint W, nint L) CallbackArgs(uint version, uint id, int code, int x, int y) =>
        version == 4 ? (Pack(x, y), Pack(code, (int)id)) : ((nint)id, code);
}

internal static class ReplacementTray
{
    // Before creation ours is zero. After creation, the only acceptable
    // Shell_TrayWnd is our own, even when another tray ranks behind it.
    internal static bool CanHost(bool home, nint shell, nint firstTray, nint nextTray, nint ours) =>
        home && shell == 0 && firstTray == ours && nextTray == 0;
}

// Count wall-clock time, not messages. A burst of queued timers must not
// exhaust the handover window while Start briefly reorders Explorer.
internal sealed class TrayHandoff
{
    private long _until, _nextCheck, _retryUntil;
    private long _nextRequest;
    private bool _refresh;

    internal void Begin(long now)
    {
        _until = now + 4000;
        _nextCheck = _retryUntil = 0;
    }

    internal bool Due(long now)
    {
        if (now < _nextCheck) return false;
        _nextCheck = now + (now < _until || _retryUntil != 0 ? 250 : 1000);
        return true;
    }

    internal bool Retry(long now)
    {
        if (_retryUntil == 0) _retryUntil = now + 2000;
        _nextCheck = now + 250;
        return now < _retryUntil;
    }

    internal void Request(long now)
    {
        if (now >= _nextRequest) _refresh = true;
    }

    internal bool Stable(long now)
    {
        _retryUntil = 0;
        if (!_refresh || now < _nextRequest) return false;
        _refresh = false;
        _nextRequest = now + 10000;
        return true;
    }
}
