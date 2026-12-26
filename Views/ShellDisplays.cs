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
    private sealed record Companion(Window Background, Window Bar);
    private readonly Dictionary<string, Companion> _companions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _displayScale = new(StringComparer.OrdinalIgnoreCase);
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
    }

    private void RetireDisplay(string device)
    {
        if (!_companions.Remove(device, out var pair)) return;
        _retiringDisplays = true;
        try
        {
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
                        pair = new Companion(NewTaskbar(new Grid { Background = Home.Background }, backdrop: true),
                            NewTaskbar(SecondaryControls(screen.Device)));
                        _companions.Add(screen.Device, pair);
                    }
                    background = pair.Background;
                    bar = pair.Bar;
                }

                PlaceSurface(background, screen.Area, taskbar: false);
                // Use the actual logical client height on this monitor. This
                // also accounts for OS scaling of a system-DPI-aware window.
                double scale = screen.Area.Height / background.ActualHeight;
                if (!double.IsFinite(scale) || scale <= 0) throw new InvalidOperationException();
                _displayScale[screen.Device] = scale;
                int barHeight = Math.Max(1, (int)Math.Round(TaskbarSlot.Height * scale));
                int header = screen.Primary ? (int)Math.Ceiling(TopBand.ActualHeight * scale) : 0;
                var area = WorkArea(screen, header, barHeight);
                PlaceSurface(bar, screen.Area with { Top = area.Area.Bottom, Height = barHeight }, taskbar: true);
                areas.Add(area);
            }
            bool initial = _usable.Count == 0;
            if (_usable.SequenceEqual(areas)) return;
            _usable = areas;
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

    private static WorkspaceScreen WorkArea(WorkspaceScreen screen, int header, int bar)
    {
        var bounds = screen.Area;
        int top = screen.Primary ? header : 0;
        if (bar < 1 || top < 0 || top + bar >= bounds.Height) throw new InvalidOperationException();
        return screen with { Area = bounds with { Top = bounds.Top + top, Height = bounds.Height - top - bar } };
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
        return Desktop.ActualHeight;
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
        row.Children.Add(arrange);
        row.Children.Add(home);
        frame.Children.Add(row);
        return new Border { Background = Theme.Bar, Padding = new Thickness(10, 7, 10, 7), Child = frame };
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
