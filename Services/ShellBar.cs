using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

// Each fixed bar owns an independent appbar reservation on its monitor.
// The sidebar can be an overlay. A horizontal taskbar always keeps its
// reservation, even when auto-hide reduces that to a slim reveal strip.
internal sealed class ShellBar : IDisposable
{
    private const uint AbmNew = 0, AbmRemove = 1, AbmQueryPos = 2, AbmSetPos = 3;
    private const uint AbmActivate = 6, AbmWindowPosChanged = 9;
    private const int AbnStateChange = 0, AbnPosChanged = 1, AbnFullscreenApp = 2;
    private const int WmDestroy = 0x02, WmActivate = 0x06, WmSettingChange = 0x1A;
    private const int WmWindowPosChanged = 0x47, WmDisplayChange = 0x7E, WmDpiChanged = 0x02E0;
    private const uint NoSize = 1, NoMove = 2, NoZOrder = 4, NoActivate = 16, NoOwnerZOrder = 0x200;
    private const int WmStyleChanged = 0x7D, ExStyle = -20;
    private const uint Topmost = 8;

    private readonly Window _window;
    private readonly string? _device;
    private readonly bool _right, _autoHide, _horizontal;
    private readonly double _thicknessDip;
    private TaskbarStyle _style;
    private int _expandedHeight;
    private int _markedHeight;
    private readonly DispatcherTimer _refresh;
    private readonly DispatcherTimer _fullScreen;
    private DispatcherTimer? _drawer;
    private Bounds _baseline, _monitor;
    private nint _nativeTray;
    private uint _nativeOwner;
    private long _animationUntil;
    private bool _followingTray;
    private HwndSource? _source;
    private nint _handle;
    private int _callback, _taskbarCreated;
    private bool _revealed, _disposed, _placing, _notifying, _restart, _lowered;
    private bool _reservedWithTray;
    private bool _orderCheckPending;
    private Bounds? _placed, _requested, _granted;

    internal event Action? PlacementChanged;
    internal event Action? VisualPositionChanged;
    internal Func<ShellBar?>? PairedTaskbar { get; init; }
    internal int NativeLiftPixels { get; private set; }
    internal event Action? DisplaysChanged;
    internal event Action? Failed;
    internal bool IsRegistered { get; private set; }

    internal ShellBar(Window window, bool right, bool autoHide, double widthDip, bool horizontal = false, string? device = null)
    {
        if (!double.IsFinite(widthDip) || widthDip <= 0)
            throw new ArgumentOutOfRangeException(nameof(widthDip));
        _window = window;
        _device = device;
        _right = right;
        _autoHide = autoHide;
        _horizontal = horizontal;
        _thicknessDip = widthDip;
        _refresh = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher)
            { Interval = TimeSpan.FromMilliseconds(100) };
        _refresh.Tick += (_, _) => Refresh();
        _fullScreen = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher)
            { Interval = TimeSpan.FromMilliseconds(1250) };
        _fullScreen.Tick += (_, _) => CheckFullScreen();
    }

    internal void ConfigureTaskbar(TaskbarStyle style)
    {
        if (!_horizontal || _disposed || _style == style) return;
        _style = style;
        _revealed = true;
        _requested = _granted = null;
        Refresh();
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
            CheckEdgeOrder();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void SetRevealed(bool show)
    {
        if ((!_autoHide && !_style.AutoHide) || _revealed == show || _disposed) return;
        _revealed = show;
        // The drawer is an overlay. Don't negotiate a new work area just
        // because the pointer entered or left the already reserved strip.
        if (_horizontal && IsRegistered && !_placing && !_restart && _placed != null)
        {
            var dpi = GetDpiForWindow(_handle);
            if (dpi == 0) { RequestRefresh(); return; }
            _expandedHeight = show ? (int)Math.Round(_style.Height(false) * dpi / 96d) : 0;
            var strip = _nativeTray == 0 ? _baseline : DrawerTarget();
            try { MarkGrip(strip); }
            catch (InvalidOperationException) { Fail(); return; }
            if (MoveVisual(Expand(strip)))
            {
                if (show) UnmarkGrip();
                NativeLiftPixels = _baseline.Top - strip.Top;
                VisualPositionChanged?.Invoke();
            }
            return;
        }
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

    // Resolve the device afresh. An unplugged display or one that became
    // primary must never result in a second reservation on the primary.
    private MonitorInfo Locate()
    {
        var result = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (_device == null)
        {
            if (!GetMonitorInfo(MonitorFromPoint(default, 1), ref result))
                throw new InvalidOperationException("Windows could not locate the primary display.");
            return result;
        }
        bool found = false;
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            if (!GetMonitorInfo(monitor, ref result) || (result.Flags & 1) != 0 ||
                !string.Equals(result.Device, _device, StringComparison.OrdinalIgnoreCase)) return true;
            found = true;
            return false;
        }, 0);
        if (!found) throw new InvalidOperationException("The requested secondary display is no longer available.");
        return result;
    }

    internal Rect WorkArea(Visual reference)
    {
        var area = Locate().Work;
        if (_horizontal && _placed is { } bar)
        {
            if (_style.Top) area.Top = Math.Min(area.Bottom - 1, Math.Max(area.Top, bar.Bottom));
            else area.Bottom = Math.Max(area.Top + 1, Math.Min(area.Bottom, bar.Top));
        }
        var dpi = VisualTreeHelper.GetDpi(reference);
        return new Rect(area.Left / dpi.DpiScaleX, area.Top / dpi.DpiScaleY,
            area.Width / dpi.DpiScaleX, area.Height / dpi.DpiScaleY);
    }

    private void Place()
    {
        bool changed;
        int oldLift = NativeLiftPixels;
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

            var display = Locate();
            uint dpi = GetDpiForWindow(_handle);
            if (dpi == 0) throw new InvalidOperationException("The toolbar window is unavailable.");
            double thickness = _horizontal ? _style.Reserved(false) : _autoHide && !_revealed ? 4 : _thicknessDip;
            int size = Math.Max(1, (int)Math.Round(thickness * dpi / 96));
            _expandedHeight = _style.AutoHide && _revealed ? (int)Math.Round(_style.Height(false) * dpi / 96d) : 0;
            Bounds target = _autoHide ? Slice(display.Work, size, _right) : Reserve(display, size);
            _baseline = target;
            _monitor = display.Monitor;
            if (_horizontal)
            {
                // Avoid overlapping an existing side rail. Never feed this
                // visual trim back into the shell's reserved rectangle.
                target.Left = Math.Max(target.Left, display.Work.Left);
                target.Right = Math.Min(target.Right, display.Work.Right);
                var windows = new WindowsTaskbar();
                nint explorer = WindowsTaskbar.ShellTaskbar();
                bool covered = NativeTrayHost.Hosting && explorer != 0 && !IsWindowVisible(explorer);
                bool automatic = !_style.Top && !covered && windows.Edge == TaskbarEdge.Bottom && windows.ReadAutoHide() == true;
                // Share the filled edge with the paired sidebar, including
                // Explorer's otherwise unused two-pixel reveal strip.
                if (!_style.Top && covered && target.Bottom >= display.Monitor.Bottom - TaskbarClearance.RevealEdge)
                    target.Bottom = display.Monitor.Bottom;
                _baseline = target;
                WatchNativeTray(automatic && _device == null);
                if (automatic) target = DrawerTarget();
                NativeLiftPixels = _baseline.Top - target.Top;
                target = Expand(target);
            }
            else if (!_autoHide) target = SidebarTarget(display.Work);
            if (target.Width <= 0 || target.Height <= 0 ||
                (_device != null && (target.Bottom > display.Monitor.Bottom || target.Top < display.Monitor.Top)))
                throw new InvalidOperationException("Windows could not allocate space for the toolbar.");

            changed = _placed != target;
            MarkGrip(target);
            if (!GetWindowRect(_handle, out var actual) || actual != target)
            {
                if (!SetWindowPos(_handle, 0, target.Left, target.Top, target.Width, target.Height, NoActivate | NoZOrder))
                    throw new InvalidOperationException("Windows could not position the toolbar.");
                changed = true;
            }
            _placed = target;
            if (!_style.AutoHide || _revealed) UnmarkGrip();
        }
        finally { _placing = false; }
        if (changed) PlacementChanged?.Invoke();
        if (oldLift != NativeLiftPixels) VisualPositionChanged?.Invoke();
    }

    // The guard accepts a short bar only while the owner has explicitly
    // marked that exact height. Mark before shrinking, clear after expanding.
    private void MarkGrip(Bounds target)
    {
        if (!_horizontal || !_style.AutoHide || _revealed || _markedHeight == target.Height) return;
        if (target.Height < 4 || !SetPropW(_handle, TaskbarGuardLink.GripProperty, target.Height))
            throw new InvalidOperationException("The taskbar reveal strip is unavailable.");
        _markedHeight = target.Height;
    }

    private void UnmarkGrip()
    {
        if (_markedHeight == 0) return;
        RemovePropW(_handle, TaskbarGuardLink.GripProperty);
        _markedHeight = 0;
    }

    private Bounds Expand(Bounds target)
    {
        if (_expandedHeight == 0) return target;
        var band = TaskbarStyle.Expand(target.Pixels, _expandedHeight, _style.Top);
        return target with { Top = band.Top, Bottom = band.Bottom };
    }

    // ABM_GETTASKBARPOS describes the docked edge. Only the live Explorer
    // window tells us how far its auto-hidden drawer currently extends.
    private void WatchNativeTray(bool enabled)
    {
        _nativeTray = 0;
        if (enabled)
        {
            nint shell = GetShellWindow(), tray = WindowsTaskbar.ShellTaskbar();
            if (shell != 0 && tray != 0 && GetWindowThreadProcessId(shell, out _nativeOwner) != 0 &&
                GetWindowThreadProcessId(tray, out uint owner) != 0 && _nativeOwner == owner)
                _nativeTray = tray;
        }
        if (_nativeTray == 0)
        {
            _drawer?.Stop();
            return;
        }
        if (_drawer == null)
        {
            _drawer = new DispatcherTimer(DispatcherPriority.Background, _window.Dispatcher)
                { Interval = TimeSpan.FromMilliseconds(80) };
            _drawer.Tick += (_, _) => FollowNativeTray();
        }
        if (!_lowered) _drawer.Start();
    }

    private Bounds DrawerTarget()
    {
        WorkspaceBounds? native = null;
        if (_nativeTray != 0)
        {
            if (GetWindowThreadProcessId(_nativeTray, out uint owner) == 0 || owner != _nativeOwner ||
                !GetWindowRect(_nativeTray, out var rect))
            {
                // A recreated shell must be verified again before we follow it.
                _drawer?.Stop();
                _nativeTray = 0;
                RequestRefresh();
            }
            else if (rect.Top < Math.Min(_baseline.Bottom, _monitor.Bottom - TaskbarClearance.RevealEdge) &&
                IsWindowVisible(_nativeTray) && !IsIconic(_nativeTray) &&
                DwmGetWindowAttribute(_nativeTray, 14, out uint cloaked, sizeof(uint)) == 0 && cloaked == 0)
                native = rect.Pixels;
        }
        var result = TaskbarClearance.Resolve(_baseline.Pixels, _monitor.Pixels, native, true);
        return new Bounds(result.Left, result.Top, result.Right, result.Bottom);
    }

    private Bounds SidebarTarget(Bounds work)
    {
        if (PairedTaskbar?.Invoke() is not { IsRegistered: true, _horizontal: true, _device: null } bar ||
            bar._placed is not { } visible || _monitor != bar._monitor) return _baseline;
        if (bar._style.Top)
            return _baseline with { Top = TaskbarClearance.JoinTop(_baseline.Pixels, work.Pixels,
                bar._baseline.Pixels, _right).Top };
        var joined = TaskbarClearance.Join(_baseline.Pixels, work.Pixels,
            bar._baseline.Pixels, visible.Pixels, _right);
        return _baseline with { Bottom = joined.Bottom };
    }

    internal void FollowCorner()
    {
        if (_disposed || _placing || _restart || _lowered || _horizontal || _autoHide || !IsRegistered) return;
        try
        {
            var display = Locate();
            if (display.Monitor == _monitor) MoveVisual(SidebarTarget(display.Work));
        }
        catch (InvalidOperationException) { RequestRefresh(); }
    }

    // A temporary visual change must not trigger another reservation or
    // activate either toolbar. Both follow the same physical pixel edge.
    private bool MoveVisual(Bounds target)
    {
        if (_placed == target) return false;
        _followingTray = true;
        try
        {
            if (!SetWindowPos(_handle, 0, target.Left, target.Top, target.Width, target.Height, NoActivate | NoZOrder))
            {
                RequestRefresh();
                return false;
            }
        }
        finally { _followingTray = false; }
        _placed = target;
        return true;
    }

    private void FollowNativeTray()
    {
        if (_disposed || _placing || _restart || _lowered || _nativeTray == 0 || !IsRegistered) return;
        var target = DrawerTarget();
        try { MarkGrip(target); }
        catch (InvalidOperationException) { Fail(); return; }
        if (MoveVisual(Expand(target)))
        {
            NativeLiftPixels = _baseline.Top - target.Top;
            _animationUntil = Environment.TickCount64 + 400;
            VisualPositionChanged?.Invoke();
        }
        // Track a slide smoothly. At rest the check is just the native owner
        // and rectangle. No timer runs on a fixed Windows taskbar or sidebar.
        var interval = TimeSpan.FromMilliseconds(Environment.TickCount64 < _animationUntil ? 16 : 80);
        if (_drawer != null && _drawer.Interval != interval) _drawer.Interval = interval;
    }

    private Bounds Reserve(MonitorInfo display, int size)
    {
        // ConfigureTaskbar clears the cached request on a change of edge,
        // size or auto-hide. Pointer reveals keep the existing reservation.
        bool hosting = NativeTrayHost.Hosting;
        if (_reservedWithTray != hosting)
        {
            // Our first reservation can predate the guard hiding Explorer.
            // The old Windows bar must not leave a second strip behind.
            _requested = _granted = null;
            _reservedWithTray = hosting;
        }
        if (hosting)
        {
            // A paired sidebar can also get a position notification during
            // a taskbar change. Keep its grant while the edge still matches.
            if (display.Monitor == _monitor && _granted is { } grant && _requested is { } request &&
                (_horizontal ? request.Height : request.Width) == size &&
                (_horizontal ? (_style.Top ? display.Work.Top == grant.Bottom : display.Work.Bottom == grant.Top) :
                 _right ? display.Work.Right == grant.Left : display.Work.Left == grant.Right))
                return grant;
            return NativeTrayHost.WithExplorerAppBar(() => Negotiate(display, size));
        }
        return Negotiate(display, size);
    }

    private Bounds Negotiate(MonitorInfo display, int size)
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
        data.Edge = _horizontal ? (_style.Top ? 1u : 3u) : _right ? 2u : 0u;
        data.Rect = display.Monitor;
        if (SHAppBarMessage(AbmQueryPos, ref data) == 0)
            throw new InvalidOperationException("Explorer could not determine the available toolbar area.");
        if (_device != null && (data.Rect.Left < display.Monitor.Left || data.Rect.Right > display.Monitor.Right ||
            data.Rect.Top < display.Monitor.Top || data.Rect.Bottom > display.Monitor.Bottom))
            throw new InvalidOperationException("Explorer returned a different taskbar display.");
        // QUERYPOS subtracts the taskbar and neighbouring appbars. Only then set
        // the inner edge, even if an existing left-side taskbar is wider than us.
        data.Rect = Slice(data.Rect, size, _right, _horizontal, _style.Top);
        // SETPOS can adjust a request. Cache both values so another bar's
        // position notification never starts a cycle of identical reservations.
        if (_requested == data.Rect && _granted is { } last &&
            (_horizontal ? (_style.Top ? display.Work.Top >= last.Bottom : display.Work.Bottom <= last.Top) :
             _right ? display.Work.Right <= last.Left : display.Work.Left >= last.Right))
            return last;
        _requested = data.Rect;
        if (SHAppBarMessage(AbmSetPos, ref data) == 0)
            throw new InvalidOperationException("Explorer could not reserve space for the toolbar.");
        _granted = data.Rect;
        return data.Rect;
    }

    private static Bounds Slice(Bounds area, int size, bool right, bool horizontal = false, bool top = false)
    {
        if (area.Width <= (horizontal ? 0 : size) || area.Height <= (horizontal ? size : 0))
            throw new InvalidOperationException("The available desktop is too small for this toolbar.");
        if (horizontal) return top ? area with { Bottom = area.Top + size } : area with { Top = area.Bottom - size };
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
        if (message == WmWindowPosChanged || (message == WmStyleChanged && wParam == ExStyle))
            CheckEdgeOrder();
        if (message == _taskbarCreated)
        {
            // Our own notification-area handoff also asks apps to register
            // again. The Explorer appbar registration is still intact.
            _restart = !NativeTrayHost.Hosting;
            _refresh.Start();
            DisplaysChanged?.Invoke();
        }
        else if (message is WmDisplayChange or WmDpiChanged ||
            (message == WmSettingChange && !_placing && wParam is 0 or 0x2F)) // SPI_SETWORKAREA
        {
            _refresh.Start();
            if (message is WmDisplayChange or WmDpiChanged) DisplaysChanged?.Invoke();
        }
        else if (IsRegistered && message == _callback)
        {
            if (wParam == AbnFullscreenApp) Lower(lParam != 0);
            else if (!_placing && wParam is AbnStateChange or AbnPosChanged) _refresh.Start();
        }
        else if (IsRegistered && !_notifying && !_followingTray && message is WmActivate or WmWindowPosChanged)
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

    // The native topmost bit can disappear without an appbar notification.
    // A maximised window's transparent resize border then gets the mouse
    // instead of the visible strip. Recheck after the native move completes.
    private bool AboveApps => (GetWindowLongW(_handle, ExStyle) & Topmost) != 0;

    private void CheckEdgeOrder()
    {
        if (_disposed || _lowered || _orderCheckPending || !(_horizontal || _autoHide) || AboveApps) return;
        _orderCheckPending = true;
        _window.Dispatcher.InvokeAsync(() =>
        {
            try
            {
                if (_disposed || _lowered || AboveApps) return;
                CheckFullScreen();
                // Retry a deferred promotion only while the edge is missing.
                if (!_disposed && !AboveApps) _fullScreen.Start();
            }
            finally { _orderCheckPending = false; }
        }, DispatcherPriority.Background);
    }

    // Overlays receive no ABN_FULLSCREENAPP. Registered bars also check
    // during recovery in case Windows missed the end-of-fullscreen message.
    private void CheckFullScreen()
    {
        if (!_disposed && SHQueryUserNotificationState(out int state) == 0)
        {
            if (_autoHide) Lower(state is 2 or 3 or 4);
            // Quiet time suppresses notifications on a new Windows account
            // but is still a normal desktop. Full-screen states take priority.
            else if (state is 5 or 6) Lower(false);
            if (!_autoHide && !_lowered && AboveApps) _fullScreen.Stop();
        }
    }

    private void Lower(bool lower)
    {
        if (_lowered == lower && (lower || AboveApps)) return;
        _lowered = lower;
        if (lower) _drawer?.Stop();
        else if (_nativeTray != 0) _drawer?.Start();
        // Keep WPF's hidden owner in its original position. Moving the owner
        // with the bar can immediately demote the strip again.
        if (!SetWindowPos(_handle, lower ? 1 : -1, 0, 0, 0, 0, NoMove | NoSize | NoActivate | NoOwnerZOrder))
            _window.Dispatcher.InvokeAsync(Fail);
        if (!_autoHide)
        {
            if (lower || !AboveApps) _fullScreen.Start();
            else _fullScreen.Stop();
        }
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
        _drawer?.Stop();
        if (_source is { IsDisposed: false }) _source.RemoveHook(WindowMessage);
        _source = null;
        UnmarkGrip();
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
        internal readonly WorkspaceBounds Pixels => new(Left, Top, Width, Height);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public uint Size;
        public Bounds Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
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
    private delegate bool MonitorCallback(nint monitor, nint dc, nint clip, nint arg);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint arg);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(NativePoint point, uint fallback);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint FindWindowW(string kind, string? title);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern uint GetWindowLongW(nint window, int index);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out uint value, int size);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Bounds rect);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool SetPropW(nint window, string name, nint value);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint RemovePropW(nint window, string name);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
