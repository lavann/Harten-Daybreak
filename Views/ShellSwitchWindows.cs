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
    private readonly Dictionary<TaskbarSurface,string?> _windowStrips=[];
    private static bool IsNativeButton(BarItem button)=>button.Tag.StartsWith("window:",StringComparison.Ordinal) ||
        button.Tag.StartsWith("pin:",StringComparison.Ordinal);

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
            var existing = strip.Apps.Where(IsNativeButton).ToDictionary(button => (string)button.Tag);
            foreach (var row in targets)
            {
                var app = apps[row.Key];
                if (device != null && !StringComparer.OrdinalIgnoreCase.Equals(app.Info.Device, device)) continue;
                if (!existing.Remove(row.Key, out var button))
                {
                    button=new BarItem(row.Key,row.Name,"\uE8A5"){Ink=Theme.BarCool,Running=true};
                    button.Click+=InstalledWindowClick;
                    button.RaiseTarget=()=>{
                        if(ReplacementActive && InstalledTargets().FirstOrDefault(t=>t.Key==button.Tag) is {} target && StillHere(target))
                            SwitchTo(target);
                    };
                    button.Another=()=>{
                        if(ReplacementActive && InstalledWindows.FirstOrDefault(w=>InstalledKey(w)==button.Tag) is {} live &&
                            IsInstalledTarget(live) && WindowApp(live) is {} installed)LaunchInstalled(installed);
                    };
                    WireSwitchButton(button,row.Key,null);
                    strip.Add(button);
                }
                button.Active=row.State=="Active";
                button.Minimised=row.State=="Minimised";
                button.Icon=InstalledIcons.Get(app);
                string verb=button.Active?"Minimise":button.Minimised?"Restore":"Switch to";
                button.Describe($"{verb} {row.Name}");
                button.Status=row.State;
            }
            if (device == null) ArrangeWindowPins(strip, existing, apps);
            foreach (var stale in existing.Values)
            {
                if (_hoverButton == stale) HideHover();
                if (stale.ContextMenu != null) stale.ContextMenu.IsOpen = false;
                strip.Remove(stale);
            }
        }
        SyncDockOrder();
    }

    private void InstalledWindowClick(object sender, RoutedEventArgs e)
    {
        if (_closing || !_replacement || !ReplacementActive || sender is not BarItem { Tag: string key } button) return;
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

    private Rect PreviewArea(BarItem anchor)
    {
        var bar = Window.GetWindow(anchor.Parent!);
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
