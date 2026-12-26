using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Daybreak;

// Each fixed bar owns an independent appbar reservation on the primary monitor.
// Auto-hide is a sidebar overlay and owns no shell edge.
internal sealed class ShellBar : IDisposable
{
    private const uint AbmNew = 0, AbmRemove = 1, AbmQueryPos = 2, AbmSetPos = 3;
    private const uint AbmActivate = 6, AbmWindowPosChanged = 9;
    private const int AbnStateChange = 0, AbnPosChanged = 1, AbnFullscreenApp = 2;
    private const int WmDestroy = 0x02, WmActivate = 0x06, WmSettingChange = 0x1A;
    private const int WmWindowPosChanged = 0x47, WmDisplayChange = 0x7E, WmDpiChanged = 0x02E0;
    private const uint NoSize = 1, NoMove = 2, NoZOrder = 4, NoActivate = 16;

    private readonly Window _window;
    private readonly bool _right, _autoHide, _bottom;
    private readonly double _thicknessDip;
    private readonly DispatcherTimer _refresh;
    private readonly DispatcherTimer _fullScreen;
    private HwndSource? _source;
    private nint _handle;
    private int _callback, _taskbarCreated;
    private bool _revealed, _disposed, _placing, _notifying, _restart, _lowered;
    private Bounds? _placed, _requested, _granted;

    internal event Action? PlacementChanged;
    internal event Action? Failed;
    internal bool IsRegistered { get; private set; }

    internal ShellBar(Window window, bool right, bool autoHide, double widthDip, bool bottom = false)
    {
        if (!double.IsFinite(widthDip) || widthDip <= 0)
            throw new ArgumentOutOfRangeException(nameof(widthDip));
        _window = window;
        _right = right;
        _autoHide = autoHide;
        _bottom = bottom;
        _thicknessDip = widthDip;
        _refresh = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher)
            { Interval = TimeSpan.FromMilliseconds(100) };
        _refresh.Tick += (_, _) => Refresh();
        _fullScreen = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher)
            { Interval = TimeSpan.FromMilliseconds(1250) };
        _fullScreen.Tick += (_, _) => CheckFullScreen();
    }

    internal void Attach()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_source != null) return;
        _handle = new WindowInteropHelper(_window).Handle;
        if (_handle == 0 || HwndSource.FromHwnd(_handle) is not { } source)
            throw new InvalidOperationException("Create the toolbar window handle before attaching.");
        _callback = RegisterWindowMessage("Harten.Daybreak.AppBar");
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        if (_callback == 0 || _taskbarCreated == 0)
            throw new InvalidOperationException("Windows could not initialise toolbar notifications.");

        _source = source;
        source.AddHook(WindowMessage);
        try
        {
            Place();
            // Check again after WPF has applied its initial window layout.
            _refresh.Start();
            if (_autoHide) _fullScreen.Start();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void SetRevealed(bool show)
    {
        if (!_autoHide || _revealed == show || _disposed) return;
        _revealed = show;
        Refresh();
    }

    // Explorer can still be updating the work area during a taskbar
    // preference change. Reconcile once its appbar notifications settle.
    internal void RequestRefresh()
    {
        if (!_disposed) _refresh.Start();
    }

    internal void Refresh()
    {
        _refresh.Stop();
        if (_source == null || _disposed || _placing) return;
        try { Place(); }
        catch (InvalidOperationException) { Fail(); }
    }

    private void Place()
    {
        bool changed;
        _placing = true;
        try
        {
            if (_restart)
            {
                _restart = false;
                // Releasing first is harmless after an Explorer restart and prevents
                // duplicate registration if the shell just rebuilt the taskbar.
                Unregister();
                _placed = null;
            }

            var display = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(MonitorFromPoint(default, 1), ref display))
                throw new InvalidOperationException("Windows could not locate the primary display.");
            uint dpi = GetDpiForWindow(_handle);
            if (dpi == 0) throw new InvalidOperationException("The toolbar window is unavailable.");
            int size = Math.Max(1, (int)Math.Round((_autoHide && !_revealed ? 4 : _thicknessDip) * dpi / 96));
            Bounds target = _autoHide ? Slice(display.Work, size, _right) : Reserve(display, size);
            if (_bottom)
            {
                // Avoid overlapping an existing side rail. Never feed this
                // visual trim back into the shell's reserved rectangle.
                target.Left = Math.Max(target.Left, display.Work.Left);
                target.Right = Math.Min(target.Right, display.Work.Right);
                if (target.Bottom == display.Monitor.Bottom)
                {
                    var windows = new WindowsTaskbar();
                    if (windows.Edge == TaskbarEdge.Bottom && windows.ReadAutoHide() == true)
                        target.Bottom -= 2; // Keep the native reveal edge reachable.
                }
            }
            if (target.Width <= 0 || target.Height <= 0)
                throw new InvalidOperationException("Windows could not allocate space for the toolbar.");

            changed = _placed != target;
            if (!GetWindowRect(_handle, out var actual) || actual != target)
            {
                if (!SetWindowPos(_handle, 0, target.Left, target.Top, target.Width, target.Height, NoActivate | NoZOrder))
                    throw new InvalidOperationException("Windows could not position the toolbar.");
                changed = true;
            }
            _placed = target;
        }
        finally { _placing = false; }
        if (changed) PlacementChanged?.Invoke();
    }

    private Bounds Reserve(MonitorInfo display, int size)
    {
        var data = Data();
        if (!IsRegistered)
        {
            if (SHAppBarMessage(AbmNew, ref data) == 0)
                throw new InvalidOperationException("Explorer could not register the toolbar.");
            IsRegistered = true;
        }

        // Start from the entire monitor every time. Work already includes our own
        // reservation on later passes and using it as the origin would cause drift.
        data.Edge = _bottom ? 3u : _right ? 2u : 0u; // ABE_BOTTOM, ABE_RIGHT or ABE_LEFT
        data.Rect = display.Monitor;
        if (SHAppBarMessage(AbmQueryPos, ref data) == 0)
            throw new InvalidOperationException("Explorer could not determine the available toolbar area.");
        // QUERYPOS subtracts the taskbar and neighbouring appbars. Only then set
        // the inner edge, even if an existing left-side taskbar is wider than us.
        data.Rect = Slice(data.Rect, size, _right, _bottom);
        // SETPOS can adjust a request. Cache both values so another bar's
        // position notification never starts a cycle of identical reservations.
        if (_requested == data.Rect && _granted is { } last &&
            (_bottom ? display.Work.Bottom <= last.Top :
             _right ? display.Work.Right <= last.Left : display.Work.Left >= last.Right))
            return last;
        _requested = data.Rect;
        if (SHAppBarMessage(AbmSetPos, ref data) == 0)
            throw new InvalidOperationException("Explorer could not reserve space for the toolbar.");
        _granted = data.Rect;
        return data.Rect;
    }

    private static Bounds Slice(Bounds area, int size, bool right, bool bottom = false)
    {
        if (area.Width <= (bottom ? 0 : size) || area.Height <= (bottom ? size : 0))
            throw new InvalidOperationException("The available desktop is too small for this toolbar.");
        if (bottom) return area with { Top = area.Bottom - size };
        return right ? area with { Left = area.Right - size } : area with { Right = area.Left + size };
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (_disposed) return 0;
        if (message == WmDestroy)
        {
            Dispose();
            return 0;
        }
        if (message == _taskbarCreated)
        {
            _restart = true;
            _refresh.Start();
        }
        else if (message is WmDisplayChange or WmDpiChanged ||
            (message == WmSettingChange && !_placing && wParam is 0 or 0x2F)) // SPI_SETWORKAREA
            _refresh.Start();
        else if (IsRegistered && message == _callback)
        {
            if (wParam == AbnFullscreenApp) Lower(lParam != 0);
            else if (!_placing && wParam is AbnStateChange or AbnPosChanged) _refresh.Start();
        }
        else if (IsRegistered && !_notifying && message is WmActivate or WmWindowPosChanged)
        {
            _notifying = true;
            try
            {
                var data = Data();
                data.Param = (wParam & 0xffff) != 0 ? 1 : 0;
                SHAppBarMessage(message == WmActivate ? AbmActivate : AbmWindowPosChanged, ref data);
            }
            finally { _notifying = false; }
        }
        return 0;
    }

    // Overlays receive no ABN_FULLSCREENAPP. Fixed bars also check while
    // lowered so a lost end-of-fullscreen message cannot strand them behind apps.
    private void CheckFullScreen()
    {
        if (!_disposed && SHQueryUserNotificationState(out int state) == 0)
        {
            if (_autoHide) Lower(state is 2 or 3 or 4);
            else if (_lowered && state == 5) Lower(false); // QUNS_ACCEPTS_NOTIFICATIONS
        }
    }

    private void Lower(bool lower)
    {
        if (_lowered == lower) return;
        _lowered = lower;
        if (!_autoHide)
        {
            if (lower) _fullScreen.Start();
            else _fullScreen.Stop();
        }
        // HWND_BOTTOM during full-screen activity, HWND_TOPMOST on return.
        if (!SetWindowPos(_handle, lower ? 1 : -1, 0, 0, 0, 0, NoMove | NoSize | NoActivate))
            _window.Dispatcher.InvokeAsync(Fail);
    }

    private void Fail()
    {
        if (_disposed) return;
        Dispose();
        Failed?.Invoke();
    }

    private void Unregister()
    {
        if (!IsRegistered) return;
        IsRegistered = false;
        _requested = _granted = null;
        var data = Data();
        SHAppBarMessage(AbmRemove, ref data);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _refresh.Stop();
        _fullScreen.Stop();
        if (_source is { IsDisposed: false }) _source.RemoveHook(WindowMessage);
        _source = null;
        Unregister();
    }

    private AppBarData Data() => new()
    {
        Size = (uint)Marshal.SizeOf<AppBarData>(), Hwnd = _handle, Callback = (uint)_callback
    };

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private record struct Bounds(int Left, int Top, int Right, int Bottom)
    {
        internal readonly int Width => Right - Left;
        internal readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public Bounds Monitor, Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public uint Size;
        public nint Hwnd;
        public uint Callback, Edge;
        public Bounds Rect;
        public nint Param;
    }

    [DllImport("shell32.dll")] private static extern nuint SHAppBarMessage(uint message, ref AppBarData data);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(NativePoint point, uint fallback);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Bounds rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
