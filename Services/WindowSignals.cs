using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Daybreak;

// Out-of-context WinEvents reach the registering UI thread. Only use the
// window identity to decide whether a fresh inventory might be needed.
internal sealed class WindowSignals : IDisposable
{
    internal const uint Foreground = 3, MoveStart = 10, MoveEnd = 11,
        Minimise = 16, Restore = 17, Desktop = 32, Destroy = 0x8001, Show = 0x8002,
        Hide = 0x8003, Location = 0x800B, Name = 0x800C, Cloak = 0x8017, Uncloak = 0x8018;

    private static readonly (uint First, uint Last)[] Ranges =
    [
        (Foreground, Foreground), (MoveStart, MoveEnd), (Minimise, Restore), (Desktop, Desktop),
        (Destroy, Hide), (Location, Name), (Cloak, Uncloak)
    ];

    private readonly HashSet<nint> _known = [];
    private readonly List<nint> _hooks = [];
    private GCHandle _root;
    private Action? _notify;
    private nint _moving;
    private long _movingAt;
    internal bool Listening => _hooks.Count == Ranges.Length;
    internal bool Private { get; set; }
    internal bool Scanning { get; set; }

    internal WindowSignals(Action notify)
    {
        _notify = notify;
        Callback callback = Receive;
        _root = GCHandle.Alloc(callback);
        try
        {
            foreach (var (first,last) in Ranges)
            {
                // Include foreground changes to Daybreak itself so the shell
                // can remove the highlight from the previous application.
                uint flags = first == Foreground ? 0u : 2u; // WINEVENT_SKIPOWNPROCESS
                nint hook = SetWinEventHook(first,last,0,callback,0,0,flags);
                if (hook == 0) { Dispose(); return; }
                _hooks.Add(hook);
            }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or
            PlatformNotSupportedException or ExternalException)
        {
            Dispose();
        }
    }

    internal void Track(IReadOnlyList<SwitchGroup> groups)
    {
        _known.Clear();
        foreach (var group in groups)
            foreach (var row in group.Windows) _known.Add(row.Handle);
    }

    internal static bool Relevant(uint kind, bool known, bool visibleRoot, bool privacy, bool dragging) => kind switch
    {
        Foreground or Desktop or MoveEnd or Minimise or Restore => true,
        Destroy or Hide or Cloak => known,
        Show or Uncloak => known || visibleRoot,
        Name => known ? !privacy : visibleRoot,
        Location => known && !dragging,
        _ => false
    };

    private void Receive(nint hook, uint kind, nint window, int obj, int child, uint thread, uint time)
    {
        try
        {
            if (_notify == null || !_hooks.Contains(hook) || obj != 0 || child != 0 ||
                (window == 0 && kind != Desktop)) return;
            long now = Environment.TickCount64;
            if (kind == MoveStart) { _moving = window; _movingAt = now; return; }
            if (kind == MoveEnd) _moving = 0;
            // A window in the capture under way can vanish before Track
            // receives the new inventory. In that case queue one follow-up.
            bool known = _known.Contains(window) || (Scanning && kind is Destroy or Hide or Cloak);
            bool visibleRoot = !known && (kind is Show or Name or Uncloak) &&
                IsWindowVisible(window) && GetAncestor(window, 2) == window &&
                (GetWindowLongW(window, -20) & 0x80) == 0;
            if (Relevant(kind,known,visibleRoot,Private,window == _moving && now - _movingAt < 30000))
                _notify();
        }
        catch (Exception) { /* Never propagate an exception into USER32. The safety scan still runs. */ }
    }

    public void Dispose()
    {
        if (_notify == null) return;
        _notify = null;
        bool released = true;
        foreach (var hook in _hooks) released &= UnhookWinEvent(hook);
        _hooks.Clear();
        _known.Clear();
        // Even an unsuccessful unhook must not retain a window or call freed code.
        if (released && _root.IsAllocated) _root.Free();
    }

    private delegate void Callback(nint hook,uint kind,nint window,int obj,int child,uint thread,uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first,uint last,nint module,
        Callback callback,uint process,uint thread,uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll",ExactSpelling=true)] private static extern uint GetWindowLongW(nint hwnd,int index);
}
