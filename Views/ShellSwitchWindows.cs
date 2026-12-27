using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class ShellHome
{
    // The primary bar reaches every app. A secondary bar mirrors just the
    // windows on its display. Surviving buttons keep their order and focus.
    private readonly Dictionary<StackPanel, string?> _windowStrips = [];
    private const double WindowButtonWidth = 44;

    private Canvas WindowStrip(string? device)
    {
        // Canvas measures independently of its children. Its final width
        // always reflects the room left after Start, pinned tools and tray.
        var strip = new StackPanel { Orientation = Orientation.Horizontal };
        var slot = new Canvas { ClipToBounds = true, Children = { strip } };
        _windowStrips.Add(strip, device);
        slot.SizeChanged += (_, _) => FitWindowButtons(strip);
        return slot;
    }

    private void FitWindowButtons(StackPanel strip)
    {
        int count = (int)Math.Floor(((Canvas)strip.Parent).ActualWidth / WindowButtonWidth);
        // Reserve one spot for a foreground window beyond the visible row.
        // The full list stays available via the switcher at every density.
        bool overflowActive = strip.Children.OfType<Button>().Skip(count).Any(b => (string)b.Tag == _front);
        if (overflowActive) count--;
        int index = 0;
        foreach (Button button in strip.Children)
            button.Visibility = index++ < count || (count >= 0 && (string)button.Tag == _front)
                ? Visibility.Visible : Visibility.Collapsed;
    }

    partial void InstalledWindowsChanged()
    {
        if (_closing || !_replacement) return;
        // A privacy change or lost shell lease clears the window list.
        // Drop pending selections too, even when previews were disabled.
        if (InstalledWindows.Count == 0 && (_shellEvents.Private || !ReplacementActive))
        {
            DismissSwitch();
            _arrange?.Panel?.Refresh();
        }
        var rows = InstalledTargets().ToArray();
        if (rows.FirstOrDefault(row => row.State == "Active") is { } active) _front = active.Key;
        else if (_front != null && !_tools.ContainsKey(_front)) _front = null;
        RefreshWindowButtons(rows);
        PaintDock();
        FitMaximisedApps();
    }

    private void RefreshWindowButtons(IEnumerable<ShellTarget> rows)
    {
        var apps = InstalledWindows.ToDictionary(InstalledKey);
        var targets = rows.Where(row => apps.ContainsKey(row.Key)).ToArray();
        foreach (var (strip, device) in _windowStrips)
        {
            var existing = strip.Children.OfType<Button>().ToDictionary(button => (string)button.Tag);
            foreach (var row in targets)
            {
                var app = apps[row.Key];
                if (device != null && !StringComparer.OrdinalIgnoreCase.Equals(app.Info.Device, device)) continue;
                if (!existing.Remove(row.Key, out var button))
                {
                    var icon = new Image { Width = 26, Height = 26 };
                    RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
                    var mark = new Border { Style = (Style)FindResource("BarMark"), Visibility = Visibility.Visible };
                    button = new Button
                    {
                        Style = (Style)FindResource("DockAction"), Width = WindowButtonWidth,
                        Tag = row.Key, Padding = new Thickness(4,0,4,0), TabIndex = 6,
                        Content = new Grid { Children = { SwitchIcon("\uE8A5"), icon, mark } }
                    };
                    button.Click += InstalledWindowClick;
                    WireSwitchButton(button, row.Key, null);
                    strip.Children.Add(button);
                }
                var parts = ((Grid)button.Content).Children;
                var source = InstalledIcons.Get(app);
                ((Image)parts[1]).Source = source;
                parts[0].Visibility = source == null ? Visibility.Visible : Visibility.Hidden;
                var marker = (Border)parts[2];
                bool active = row.State == "Active", minimised = row.State == "Minimised";
                marker.Width = active ? 20 : 7;
                marker.Background = active ? Theme.BarAccent : Theme.BarMuted;
                marker.Opacity = minimised ? .5 : 1;
                button.Background = active ? Theme.BarAlt : Brushes.Transparent;
                string verb = active ? "Minimise" : minimised ? "Restore" : "Switch to";
                button.ToolTip = $"{verb} {row.Name}";
                AutomationProperties.SetName(button, (string)button.ToolTip);
                AutomationProperties.SetItemStatus(button, row.State);
            }
            if (device == null) ArrangeWindowPins(strip, existing, apps);
            foreach (var stale in existing.Values)
            {
                if (_hoverButton == stale) HideHover();
                if (stale.ContextMenu != null) stale.ContextMenu.IsOpen = false;
                strip.Children.Remove(stale);
            }
            FitWindowButtons(strip);
        }
    }

    private void InstalledWindowClick(object sender, RoutedEventArgs e)
    {
        if (_closing || !_replacement || !ReplacementActive || sender is not Button { Tag: string key } button) return;
        nint foreground = DockForeground(button);
        CloseStart();
        CloseTray();
        DismissSwitch();
        // Resolve at click time, not from a previous poll or the caption.
        var target = InstalledTargets().FirstOrDefault(row => row.Key == key);
        if (target == null || !StillHere(target)) return;
        if (foreground == target.Handle && !IsIconic(target.Handle)) MinimiseInstalled(target);
        else SwitchTo(target);
    }

    private Rect PreviewArea(Button anchor)
    {
        var bar = Window.GetWindow(anchor);
        var display = _companions.Values.FirstOrDefault(item => item.Bar == bar);
        if (display == null) return TrayArea();
        var background = display.Background;
        var point = background.PointToScreen(new Point());
        var dpi = VisualTreeHelper.GetDpi(background);
        double height = display.Bar.ActualHeight;
        return new Rect(point.X / dpi.DpiScaleX, point.Y / dpi.DpiScaleY + (_barStyle.Top ? height : 0),
            background.ActualWidth, Math.Max(1, background.ActualHeight - height));
    }
}
