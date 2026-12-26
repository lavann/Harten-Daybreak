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

    internal static bool TryRead(ReadOnlySpan<byte> bytes, out TrayPacket packet)
    {
        packet = default;
        if (bytes.Length < Size || bytes.Length > 4096) return false;
        uint operation = UInt(bytes, 4), flags = UInt(bytes, 20);
        if (operation > 4 || UInt(bytes, 8) < 88) return false;
        nint owner = unchecked((int)UInt(bytes, 12));
        var guid = (flags & 0x20) == 0 ? Guid.Empty : new Guid(bytes.Slice(944, 16));
        if (owner == 0 && (operation == 0 || guid == Guid.Empty)) return false;
        bool? hidden = (flags & 8) != 0 && (UInt(bytes, 292) & 1) != 0 ? (UInt(bytes, 288) & 1) != 0 : null;
        string tip = "";
        if ((flags & 4) != 0)
        {
            tip = Encoding.Unicode.GetString(bytes.Slice(32, 256));
            int nul = tip.IndexOf('\0');
            if (nul >= 0) tip = tip[..nul];
            tip = tip.ReplaceLineEndings(" ").Trim();
        }
        packet = new(operation, owner, UInt(bytes, 16), flags, UInt(bytes, 24),
            unchecked((int)UInt(bytes, 28)), tip, hidden, UInt(bytes, 808), guid);
        return true;
    }

    internal static uint UInt(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    internal static nint Pack(int lo, int hi) => unchecked((lo & 0xffff) | (hi << 16));

    internal static (nint W, nint L) CallbackArgs(uint version, uint id, int code, int x, int y) =>
        version == 4 ? (Pack(x, y), Pack(code, (int)id)) : ((nint)id, code);
}
