using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;

namespace Daybreak;

// A private session-local rendezvous between the two packaged processes.
// No path, commands or application data cross the link. Each field has one
// writer. Publish the replacement HWNDs before publishing the new sequence.
internal sealed class TaskbarGuardLink : IDisposable
{
    internal const int MaxDisplays = 32;
    internal const string GripProperty = "Harten.Daybreak.AutoHideGrip";
    // A normal replacement must be full-height. Only an opted-in auto-hide
    // window can instead present a verified, on-screen reveal strip.
    internal static bool VisibleHeight(int height, nint markedHeight, int onScreen) =>
        (height >= 20 && onScreen >= 20) || (markedHeight >= 4 && markedHeight == height && onScreen >= height);
    internal const long Timeout = 8000;
    // Both implementations use this same sleep-excluding Windows clock.
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool QueryUnbiasedInterruptTime(out ulong value);
    internal static long Now => QueryUnbiasedInterruptTime(out var value) ? (long)(value/10000) : 0;
    private const int Generation = 24, FirstBar = 32;
    private const int Hidden = FirstBar + (MaxDisplays + 1) * 2 * 8;
    private const int Size = Hidden + MaxDisplays * 8;
    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;

    internal TaskbarGuardLink(string id, bool create)
    {
        string name = @"Local\Harten.Daybreak.Taskbar." + id;
        _file = create ? MemoryMappedFile.CreateNew(name, Size) : MemoryMappedFile.OpenExisting(name);
        try { _view = _file.CreateViewAccessor(0, Size); }
        catch { _file.Dispose(); throw; }
    }

    // Owner writes ChildId, Stop and heartbeat. Child writes State and hidden HWNDs.
    internal int ChildId { get => _view.ReadInt32(0); set => _view.Write(0, value); }
    internal bool Stop { get => _view.ReadInt32(4) != 0; set => _view.Write(4, value ? 1 : 0); }
    internal long Heartbeat { get => _view.ReadInt64(8); set => _view.Write(8, value); }
    internal int State { get => _view.ReadInt32(16); set => _view.Write(16, value); }
    internal bool Managed { get => _view.ReadInt32(20) != 0; set => _view.Write(20, value ? 1 : 0); }
    internal const int Ready = 1, Releasing = 2, Restored = 3;

    internal static bool TimedOut(long now, long beat) => beat <= 0 || beat > now || now - beat >= Timeout;
    internal static bool ValidBars(nint[] bars) => bars.Length is > 0 and <= MaxDisplays &&
        Array.TrueForAll(bars, bar => bar != 0) && bars.Distinct().Count() == bars.Length;

    private static int Offset(int seq) => FirstBar + (seq & 1) * (MaxDisplays + 1) * 8;

    internal bool Publish(nint[] bars)
    {
        if (!ValidBars(bars)) { Stop = true; return false; }
        int seq = unchecked(_view.ReadInt32(Generation) + 1), start = Offset(seq);
        _view.Write(start, bars.Length);
        for (int i = 0; i < bars.Length; i++) _view.Write(start + (i + 1) * 8, (long)bars[i]);
        _view.Write(Generation, seq);
        Heartbeat = Now;
        return true;
    }

    internal nint[] ReadBars()
    {
        // If an ordinary heartbeat lands mid-read, sample the completed
        // buffer again before concluding that the replacement bar was lost.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            int seq = _view.ReadInt32(Generation), start = Offset(seq);
            int count = _view.ReadInt32(start);
            if (count is < 1 or > MaxDisplays) return [];
            var bars = new nint[count];
            for (int i = 0; i < count; i++) bars[i] = (nint)_view.ReadInt64(start + (i + 1) * 8);
            if (seq == _view.ReadInt32(Generation)) return ValidBars(bars) ? bars : [];
        }
        return [];
    }

    // Retain the exact native windows we hid, so if the helper itself dies
    // the owner can restore just those windows, after revalidating Explorer.
    internal nint At(int i) => (nint)_view.ReadInt64(Hidden + i * 8);
    internal void Track(int i, nint window) => _view.Write(Hidden + i * 8, (long)window);

    public void Dispose()
    {
        _view.Dispose();
        _file.Dispose();
    }
}
