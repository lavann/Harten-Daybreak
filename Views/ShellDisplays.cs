using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class ShellHome
{
    private sealed record Companion(Window Background, Window Bar, TaskbarReveal Reveal);
    private readonly Dictionary<string, Companion> _companions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _displayScale = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Window, (WorkspaceBounds Screen, double Scale)> _barScreens = [];
    private readonly Dictionary<string, WorkspaceBounds> _maximised = [];
    private IReadOnlyList<WorkspaceScreen> _usable = [];
    private HwndSource? _displaySource;
    private DispatcherTimer? _displayTimer;
    private bool _retiringDisplays;

    // Preview uses Windows' regular work areas. Only the independent desktop
    // has its own taskbars and an emergency return control along the upper edge.
    internal IReadOnlyList<WorkspaceScreen> ArrangeScreens() => _trial ? _usable : WorkspaceWindows.Screens();

    private void StartDisplays()
    {
        _displaySource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _displaySource?.AddHook(DisplayMessage);
        _displayTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(225) };
        _displayTimer.Tick += (_, _) => RefreshDisplays();
        RefreshDisplays();
    }

    private nint DisplayMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message is 0x007E or 0x02E0) QueueDisplays(); // WM_DISPLAYCHANGE, WM_DPICHANGED
        if (message == 0x218 && wParam is 7 or 18) _installedWatch?.Request(); // resume
        return 0;
    }

    private void QueueDisplays()
    {
        if (_closing || _displayTimer == null) return;
        _displayTimer.Stop();
        _displayTimer.Start();
    }

    private void StopDisplays()
    {
        _displayTimer?.Stop();
        _displayTimer = null;
        if (_displaySource is { IsDisposed: false }) _displaySource.RemoveHook(DisplayMessage);
        _displaySource = null;
        foreach (var name in _companions.Keys.ToArray()) RetireDisplay(name);
        _barScreens.Clear();
        _windowStrips.Clear();
        _maximised.Clear();
    }

    private void RetireDisplay(string device)
    {
        if (!_companions.Remove(device, out var pair)) return;
        _retiringDisplays = true;
        try
        {
            pair.Reveal.Dispose();
            _barScreens.Remove(pair.Bar);
            foreach (var (strip, name) in _windowStrips.ToArray())
                if (StringComparer.OrdinalIgnoreCase.Equals(device, name))
                {
                    if (_hoverButton?.Parent == strip) HideHover();
                    if (_reorders.Remove(strip,out var order)) order.Dispose();
                    _windowStrips.Remove(strip);
                }
            pair.Bar.Close();
            pair.Background.Close();
        }
        finally { _retiringDisplays = false; }
    }

    private void RefreshDisplays()
    {
        _displayTimer?.Stop();
        if (_closing || _taskbar == null) return;
        try
        {
            var screens = WorkspaceWindows.Displays().Where(screen => screen.Area.Valid).ToArray();
            if (screens.Count(s => s.Primary) != 1) throw new InvalidOperationException();
            CloseStart();
            CloseTray();
            foreach (var device in _companions.Keys.ToArray())
                if (!screens.Any(s => !s.Primary && string.Equals(s.Device, device, StringComparison.OrdinalIgnoreCase)))
                    RetireDisplay(device);

            _displayScale.Clear();
            var areas = new List<WorkspaceScreen>(screens.Length);
            foreach (var screen in screens)
            {
                Window background = this, bar = _taskbar;
                if (!screen.Primary)
                {
                    if (!_companions.TryGetValue(screen.Device, out var pair))
                    {
                        var controls=SecondaryControls(screen.Device);
                        var secondary = NewTaskbar(controls);
                        NativeTaskbar.Attach(secondary,controls,controls.ContextMenu);
                        pair = new Companion(NewTaskbar(new Grid { Background = Home.Background }, backdrop: true),
                            secondary, WatchShellBar(secondary));
                        _companions.Add(screen.Device, pair);
                        pair.Reveal.Apply(_barStyle.AutoHide);
                    }
                    background = pair.Background;
                    bar = pair.Bar;
                    ShellWallpaper(screen.Device, (Grid)background.Content);
                }

                PlaceSurface(background, screen.Area, taskbar: false);
                // Use the actual logical client height on this monitor. This
                // also accounts for OS scaling of a system-DPI-aware window.
                double scale = screen.Area.Height / background.ActualHeight;
                if (!double.IsFinite(scale) || scale <= 0) throw new InvalidOperationException();
                _displayScale[screen.Device] = scale;
                _barScreens[bar] = (screen.Area, scale);
                int barHeight = Math.Max(1, (int)Math.Round(_barStyle.Reserved(true) * scale));
                int header = screen.Primary ? (int)Math.Ceiling(TopBand.ActualHeight * scale) : 0;
                bool shown = screen.Primary ? _primaryReveal?.Shown != false : _companions[screen.Device].Reveal.Shown;
                PlaceTrialBar(bar, shown);
                var space = _barStyle.Work(screen.Area, header, barHeight);
                if (screen.Primary && _agentWindow != null)
                {
                    int inset = Math.Max(1, (int)Math.Round(AgentInset * scale));
                    if (space.Width <= inset) throw new InvalidOperationException();
                    PlaceSurface(_agentWindow, space with { Left = _sidebarLeft ? space.Left : space.Right - inset,
                        Width = inset }, taskbar:true);
                    space = space with { Left = space.Left + (_sidebarLeft ? inset : 0), Width = space.Width - inset };
                }
                areas.Add(screen with { Area = space });
            }
            bool initial = _usable.Count == 0;
            if (_usable.SequenceEqual(areas)) return;
            _usable = areas;
            if (_replacement)
            {
                _installedWatch?.Request();
                RefreshWindowButtons(InstalledTargets());
                FitMaximisedApps();
            }
            if (initial) return;
            foreach (var tool in _tools.Values.ToArray()) FitTool(tool);
            RecoverDetachedApps();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            // A partial desktop could hide recovery controls. Let the existing
            // supervisor restore Explorer before allowing the worker to close.
            Dispatcher.InvokeAsync(ReturnToExplorer);
        }
    }

    // There is no Explorer work area in the replacement. Keep the native
    // maximised state and the app's saved restore rectangle. Never modify the
    // system work area, resize borderless full-screen apps or continually
    // fight a window which declines the requested rectangle.
    private void FitMaximisedApps()
    {
        if (_closing || !_replacement || !ReplacementActive || _usable.Count == 0) return;
        var remaining = new HashSet<string>(_maximised.Keys);
        foreach (var row in InstalledWindows)
        {
            if (row.Info.State != "Maximized") continue;
            string key = InstalledKey(row);
            var display = _usable.FirstOrDefault(screen =>
                StringComparer.OrdinalIgnoreCase.Equals(row.Info.Device, screen.Device));
            if (display == null) continue;
            var area = display.Area;
            remaining.Remove(key);
            if (_maximised.TryGetValue(key, out var previous) && previous == area) continue;
            const int style = -16, required = 0x01000000 | 0x00C00000 | 0x00040000; // MAXIMIZE | CAPTION | THICKFRAME
            if (!area.Valid || !IsInstalledTarget(row) || (GetWindowLongW(row.Handle, style) & required) != required)
                continue;
            nint old = SetThreadDpiAwarenessContext(-4);
            if (old == 0) continue;
            try
            {
                _maximised[key] = area;
                SetWindowPos(row.Handle, 0, area.Left, area.Top, area.Width, area.Height,
                    0x4214); // ASYNCWINDOWPOS | NOOWNERZORDER | NOACTIVATE | NOZORDER
            }
            finally { SetThreadDpiAwarenessContext(old); }
        }
        foreach (string stale in remaining) _maximised.Remove(stale);
    }

    internal void RefreshSecondaryWallpapers()
    {
        foreach (var (device, pair) in _companions)
            ShellWallpaper(device, (Grid)pair.Background.Content);
    }

    private void PlaceTrialBar(Window bar, bool shown)
    {
        if (!_barScreens.TryGetValue(bar, out var display) || _closing) return;
        int height = Math.Max(1, (int)Math.Round(display.Scale *
            (shown ? _barStyle.Height(true) : TaskbarStyle.Grip)));
        if (bar != _taskbar && bar.Content is Border frame)
            frame.LayoutTransform = new ScaleTransform(_barStyle.Height(true) / 64d, _barStyle.Height(true) / 64d);
        PlaceSurface(bar, TaskbarStyle.Expand(display.Screen, height, _barStyle.Top), taskbar: true);
    }

    private static void PlaceSurface(Window surface, WorkspaceBounds target, bool taskbar)
    {
        if (!surface.IsVisible)
        {
            // Initial WPF placement is only a hint. Commit the exact physical
            // rectangle after Windows has assigned the HWND to its monitor.
            var dpi = VisualTreeHelper.GetDpi(surface);
            surface.Left = target.Left / dpi.DpiScaleX;
            surface.Top = target.Top / dpi.DpiScaleY;
            surface.Width = target.Width / dpi.DpiScaleX;
            surface.Height = target.Height / dpi.DpiScaleY;
            surface.Show();
        }
        nint hwnd = new WindowInteropHelper(surface).Handle;
        nint old = SetThreadDpiAwarenessContext(-4); // PER_MONITOR_AWARE_V2
        if (old == 0) throw new InvalidOperationException();
        try
        {
            // Never activate a surface or move its owner. The backdrop stays
            // behind every application, the taskbar above maximised windows.
            if (!SetWindowPos(hwnd, taskbar ? -1 : 1, target.Left, target.Top, target.Width, target.Height, 0x210))
                throw new InvalidOperationException();
        }
        finally { SetThreadDpiAwarenessContext(old); }
        surface.UpdateLayout();
    }

    private double StartSpace(Button anchor)
    {
        if (anchor.Tag is string device && _companions.TryGetValue(device, out var pair))
            return pair.Background.ActualHeight - pair.Bar.ActualHeight - 16;
        return Desktop.ActualHeight - Math.Max(0, TaskbarSlot.Height - _barStyle.Reserved(true));
    }

    private Border SecondaryControls(string device)
    {
        var frame = new DockPanel();
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        Button Add(FrameworkElement symbol, string name, double labelWidth, RoutedEventHandler click)
        {
            var label = new TextBlock { Text = name, Style = (Style)FindResource("DockText") };
            var button = new Button
            {
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { symbol, label } },
                Style = (Style)FindResource("DockAction"), Tag = device, ToolTip = name
            };
            AutomationProperties.SetName(button, name);
            button.Click += click;
            frame.SizeChanged += (_, e) => label.Visibility = e.NewSize.Width < labelWidth ? Visibility.Collapsed : Visibility.Visible;
            return button;
        }
        Path Icon(Geometry data, Brush ink) => new() { Style = (Style)FindResource("Outline"), Data = data, Stroke = ink };
        var start = Add(new Image { Source = Logo.Source, Width = 29, Height = 29 }, "Start", 470, StartClick);
        var arrange = Add(Icon(((Path)ArrangeButton.Content).Data, Theme.BarCool), "Arrange", 420, ArrangeClick);
        var home = Add(Icon(((Path)HomeButton.Content).Data, Theme.BarInk), "Minimise all", 550, MinimiseAll);
        var back = Add(Icon(Geometry.Parse("M11,4 L3,12 11,20 M4,12 H21"), Theme.BarAccent),
            "Return to Explorer", 360, ReturnClick);
        back.Background = Theme.BarAlt;
        DockPanel.SetDock(back, Dock.Right);
        frame.Children.Add(back);
        row.Children.Add(start);
        if (_replacement)
            row.Children.Add(Add(SwitchIcon("\uE7C4"), "Switch windows", 780, (_, _) => OpenSwitcher()));
        row.Children.Add(arrange);
        row.Children.Add(home);
        frame.Children.Add(row);
        if (_replacement) frame.Children.Add(WindowStrip(device));
        return new Border { Background = Theme.Bar, Padding = new Thickness(10, 7, 10, 7), Child = frame,
            ContextMenu = PersonaliseMenu() };
    }

    private void SetToolLimits(Window tool, double width, double height)
    {
        foreach (var display in _usable)
        {
            double scale = _displayScale[display.Device];
            width = Math.Min(width, display.Area.Width / scale);
            height = Math.Min(height, display.Area.Height / scale);
        }
        // Leave space for a third-width or half-height snap.
        tool.MinWidth = Math.Min(tool.MinWidth, Math.Max(1, Math.Floor(width / 3)));
        tool.MinHeight = Math.Min(tool.MinHeight, Math.Max(1, Math.Floor(height / 2)));
    }

    private void TrackTrialTool(Window tool)
    {
        // Do not constrain LocationChanged. Dragging from one display to the
        // next requires crossing their common edge before the move ends.
        tool.SourceInitialized += (_, _) =>
        {
            var source = (HwndSource)PresentationSource.FromVisual(tool);
            source.AddHook((nint hwnd, int msg, nint w, nint l, ref bool handled) =>
            {
                if (msg == 0x0232) Dispatcher.InvokeAsync(() => FitTool(tool), DispatcherPriority.Background);
                return 0; // WM_EXITSIZEMOVE
            });
        };
        tool.StateChanged += (_, _) =>
        {
            if (!_closing && tool.WindowState != WindowState.Minimized)
                Dispatcher.InvokeAsync(() => FitTool(tool), DispatcherPriority.Background);
        };
    }

    private void FitTool(Window tool)
    {
        if (_closing || _usable.Count == 0 || !_tools.ContainsValue(tool)) return;
        SetToolLimits(tool, double.MaxValue, double.MaxValue);
        nint hwnd = new WindowInteropHelper(tool).Handle;
        bool Owns() => !_closing && tool.IsVisible && _tools.ContainsValue(tool) &&
            new WindowInteropHelper(tool).Handle == hwnd;
        var pose = WindowPlacement.Inspect(hwnd, Owns);
        if (pose == null || pose.State == "Minimized") return;
        var area = SnapLayout.Current(pose.Bounds, _usable).Area;
        var target = pose.State == "Maximized" ? area : SnapLayout.Fit(pose.Bounds, area);
        if (!WindowPlacement.Matches(pose, target, "Normal"))
            _ = WindowPlacement.ApplyAsync(hwnd, Owns, target, "Normal");
    }

    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);
}
