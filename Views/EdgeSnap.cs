using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

// Out-of-context accessibility events mark the boundaries of a native move.
// No input hook or simulated input. Only a live drag runs the preview timer.
internal sealed class EdgeSnap : IDisposable
{
    private const uint MoveStart = 0x000A, MoveEnd = 0x000B;
    private const int LeftButton = 1, Shift = 0x10, Escape = 0x1B;
    private readonly SnapSession _session;
    private readonly DispatcherTimer _timer;
    private readonly Dispatcher _dispatcher;
    private readonly WinEventProc _callback;
    private GCHandle _root;
    private nint _hook;
    private int _generation;
    private Gesture? _drag;
    private Destination? _shown;
    private Window? _overlay;
    private long _released;

    private sealed record Gesture(ArrangeItem Item, WindowPose Original, uint Dpi, uint Thread, uint Process,
        long Started, Point Start, WorkspaceScreen[] Displays, WorkspaceScreen[] Work);
    private sealed record Destination(WorkspaceScreen Screen, SnapZone Zone);

    private EdgeSnap(SnapSession session, Dispatcher dispatcher)
    {
        _session = session;
        _dispatcher = dispatcher;
        _callback = Event;
        _timer = new DispatcherTimer(DispatcherPriority.Input, dispatcher) { Interval = TimeSpan.FromMilliseconds(40) };
        _timer.Tick += Tick;
    }

    internal static EdgeSnap? TryStart(SnapSession session)
    {
        if (!OperatingSystem.IsWindows() || Application.Current?.Dispatcher is not { } dispatcher ||
            !dispatcher.CheckAccess() || dispatcher.HasShutdownStarted) return null;
        var listener = new EdgeSnap(session, dispatcher);
        listener._root = GCHandle.Alloc(listener._callback);
        try
        {
            // WINEVENT_OUTOFCONTEXT = 0. Include Daybreak's own movable tools.
            listener._hook = SetWinEventHook(MoveStart, MoveEnd, 0, listener._callback, 0, 0, 0);
            if (listener._hook == 0) return null;
            dispatcher.ShutdownStarted += listener.Shutdown;
            return listener;
        }
        finally { if (listener._hook == 0) listener._root.Free(); }
    }

    private static bool Down(int key) => GetAsyncKeyState(key) < 0;
    private bool Held() => (_session.PlainSides || Down(Shift)) && !Down(Escape);

    private static bool Matches(nint window, uint thread, uint pid) =>
        WorkspaceWindows.Foreground == window && thread != 0 &&
        GetWindowThreadProcessId(window, out uint current) == thread && current == pid;

    // Do not enumerate windows or create WPF surfaces inside the native
    // callback. A delayed callback cannot start a second, unrelated gesture.
    private void Event(nint hook, uint kind, nint window, int obj, int child, uint thread, uint time)
    {
        if (_hook == 0 || hook != _hook || _dispatcher.HasShutdownStarted) return;
        try
        {
            int generation = ++_generation;
            _timer.Stop();
            bool fresh = unchecked(GetTickCount() - time) < 500;
            bool valid = fresh && obj == 0 && child == 0 && window != 0 && !_session.Busy &&
                window == WorkspaceWindows.Foreground && Held();
            if (kind == MoveStart && valid && Down(LeftButton) &&
                GetWindowThreadProcessId(window, out uint pid) == thread &&
                WorkspaceWindows.ObservePose(window, () => Matches(window, thread, pid), out uint dpi)
                    is { State: "Normal" or "Maximized", Resizable: true } original && dpi != 0)
            {
                _dispatcher.InvokeAsync(() => Begin(generation, window, thread, pid, original, dpi), DispatcherPriority.Input);
                return;
            }
            if (_drag == null) return;
            var drag = _drag;
            bool dropped = kind == MoveEnd && valid && !Down(LeftButton) && window == drag.Item.Handle &&
                thread == drag.Thread && Matches(window, thread, drag.Process);
            var target = dropped ? UnderCursor(drag) : null;
            _dispatcher.InvokeAsync(() => End(generation, drag, target), DispatcherPriority.Input);
        }
        catch (Exception) { _dispatcher.InvokeAsync(Cancel, DispatcherPriority.Input); }
    }

    private void Begin(int generation, nint window, uint thread, uint pid, WindowPose original, uint dpi)
    {
        if (generation != _generation) return;
        Cancel();
        try
        {
            if (!Down(LeftButton) || !Held() || _session.Busy || !Matches(window, thread, pid)) return;
            var item = _session.Windows().FirstOrDefault(w => w.Handle == window);
            if (item == null || !item.Owns() || !GetPhysicalCursorPos(out var start)) return;
            var drag = new Gesture(item, original, dpi, thread, pid, Environment.TickCount64, start,
                WorkspaceWindows.Displays().ToArray(), _session.Screens().ToArray());
            if (generation != _generation || drag.Work.Length == 0 || !Matches(window, thread, pid)) return;
            _drag = drag;
            _timer.Start();
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Cancel(); }
    }

    private Destination? UnderCursor(Gesture drag)
    {
        if (!GetPhysicalCursorPos(out var point)) return null;
        int threshold = Math.Clamp((int)(GetDpiForWindow(drag.Item.Handle) / 8), 8, 48);
        foreach (var display in drag.Displays)
        {
            if (!display.Area.Valid || SnapLayout.Edge(display.Area, point.X, point.Y, threshold,
                sidesOnly: _session.PlainSides && !Down(Shift)) is not { } zone)
                continue;
            var work = drag.Work.FirstOrDefault(s => s.Device == display.Device);
            if (work != null) return new(work, zone);
        }
        return null;
    }

    // Move and size share the same WinEvents. Require a translation with
    // unchanged dimensions, allowing proportional DPI changes across displays.
    private static bool Moving(Gesture drag, out bool translated)
    {
        translated = false;
        var hwnd = drag.Item.Handle;
        var pose = WorkspaceWindows.ObservePose(hwnd, () => Matches(hwnd, drag.Thread, drag.Process), out uint dpi);
        // Windows can send MOVE_START before restoring a maximised title bar.
        // It can't be a border resize while maximised. Wait for the restore.
        if (drag.Original.State == "Maximized" && pose is { State: "Maximized" }) return Down(LeftButton);
        if (pose is not { State: "Normal", Resizable: true } || dpi == 0) return false;
        var start = drag.Original.Bounds;
        var now = pose.Bounds;
        bool Same(int before, int after) => before == after || (dpi != drag.Dpi &&
            Math.Abs((long)before * dpi - (long)after * drag.Dpi) <= drag.Dpi);
        translated = now.Left != start.Left || now.Top != start.Top;
        return drag.Original.State == "Maximized" || Same(start.Width, now.Width) && Same(start.Height, now.Height);
    }

    private void Tick(object? sender, EventArgs e)
    {
        try
        {
            if (_drag is not { } drag || !Held() || _session.Busy ||
                Environment.TickCount64 - drag.Started > 60000 || !Moving(drag, out bool moved))
            { Cancel(); return; }
            // A release can precede the queued END event. Never apply from a
            // timer, and abandon the gesture if Windows omits the end event.
            if (!Down(LeftButton))
            {
                if (_released == 0) _released = Environment.TickCount64;
                else if (Environment.TickCount64 - _released >= 250) Cancel();
                return;
            }
            if (_released != 0) { Cancel(); return; }
            // With outline-only dragging (common on remote displays) the
            // window rectangle stays still until the native move finishes.
            // The pointer can earn a preview, never an unverified placement.
            bool travelled = GetPhysicalCursorPos(out var at) &&
                (Math.Abs((long)at.X - drag.Start.X) >= 8 || Math.Abs((long)at.Y - drag.Start.Y) >= 8);
            var target = moved || travelled ? UnderCursor(drag) : null;
            if (target == _shown) return;
            _shown = null;
            if (target == null) { _overlay?.Hide(); return; }
            if (!Unchanged(drag)) { Cancel(); return; }
            Preview(SnapLayout.Target(target.Screen.Area, target.Zone));
            _shown = target;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { Cancel(); }
    }

    private bool Unchanged(Gesture drag) => drag.Item.Owns() &&
        drag.Work.SequenceEqual(_session.Screens()) && drag.Displays.SequenceEqual(WorkspaceWindows.Displays());

    private async void End(int generation, Gesture drag, Destination? target)
    {
        if (generation != _generation) return;
        // A quick flick can finish before the first preview tick. Only
        // accept a plain side in that case, still requiring real translation.
        bool confirm = target != null && ReferenceEquals(_drag, drag) &&
            (target == _shown || (_shown == null && _session.PlainSides && !Down(Shift)
                && target.Zone is SnapZone.Left or SnapZone.Right));
        Cancel();
        if (!confirm || target == null) return;
        try
        {
            for (int pass = 0; ; pass++)
            {
                if (_hook == 0 || generation != _generation || _session.Busy || Down(LeftButton) ||
                    !Moving(drag, out bool moved)) return;
                if (moved) break;
                if (pass == 6) return;
                await Task.Delay(20);
            }
            if (!Unchanged(drag) || generation != _generation) return;
            string result = await _session.Apply(drag.Item, target.Screen, "snap", target.Zone, drag.Original);
            if (_hook != 0 && result.Length > 0 && !result.StartsWith("Snapped to ", StringComparison.Ordinal))
                _session.Report(result);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (_hook != 0) _session.Report("Couldn’t snap this window. Try Arrange windows.");
        }
    }

    private void Preview(WorkspaceBounds bounds)
    {
        if (_overlay == null)
        {
            _overlay = new Window
            {
                Title = "Daybreak snap preview", Width = 1, Height = 1, WindowStyle = WindowStyle.None,
                WindowStartupLocation = WindowStartupLocation.Manual, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, ShowActivated = false, Focusable = false, IsHitTestVisible = false,
                AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true,
                Content = new Border { BorderBrush = Theme.Accent, BorderThickness = new Thickness(3),
                    CornerRadius = new CornerRadius(10), Margin = new Thickness(3), Opacity = .85,
                    Child = new Border { Background = Theme.Accent, Opacity = .22, CornerRadius = new CornerRadius(7) } }
            };
            nint handle = new WindowInteropHelper(_overlay).EnsureHandle();
            const int styles = 0x08000000 | 0x80 | 0x20; // NOACTIVATE, TOOLWINDOW, TRANSPARENT on a layered window
            SetWindowLongW(handle, -20, GetWindowLongW(handle, -20) | styles);
            if ((GetWindowLongW(handle, -20) & styles) != styles) throw new InvalidOperationException();
        }
        if (!_overlay.IsVisible) _overlay.Show();
        nint previous = SetThreadDpiAwarenessContext(-4);
        try
        {
            if (previous == 0 || !SetWindowPos(new WindowInteropHelper(_overlay).Handle, -1, bounds.Left,
                bounds.Top, bounds.Width, bounds.Height, 0x10)) throw new InvalidOperationException();
        }
        finally { if (previous != 0) SetThreadDpiAwarenessContext(previous); }
    }

    private void Cancel()
    {
        _timer.Stop();
        _drag = null;
        _shown = null;
        _released = 0;
        var window = _overlay;
        _overlay = null;
        window?.Close();
    }

    private void Shutdown(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        if (_hook == 0) return;
        nint hook = _hook;
        _hook = 0;
        _generation++;
        _dispatcher.ShutdownStarted -= Shutdown;
        _timer.Tick -= Tick;
        if (UnhookWinEvent(hook)) _root.Free();
        Cancel();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { internal int X, Y; }
    private delegate void WinEventProc(nint hook, uint kind, nint window, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first, uint last, nint module,
        WinEventProc callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll")] private static extern uint GetTickCount();
    [DllImport("user32.dll")] private static extern bool GetPhysicalCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLongW(nint window, int index, int value);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint order, int x, int y, int w, int h, uint flags);
}
