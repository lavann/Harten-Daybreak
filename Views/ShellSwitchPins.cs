using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Daybreak;

internal sealed partial class ShellHome
{
    // Pins share the Installed apps list and last only for this session.
    // Reopen through that same catalogue. A running window's caption, path
    // or arguments are never launch material.
    private readonly Dictionary<string, (InstalledApp App, Button Launcher)> _windowPins = [];

    private static bool UtilityMatches(InstalledApp app, LiveWindow row) =>
        app.Id.StartsWith("system:", StringComparison.Ordinal) &&
        InstalledShell.UtilityPath(app.Id["system:".Length..]) is { } program &&
        StringComparer.OrdinalIgnoreCase.Equals(program, row.ImagePath);

    private static InstalledApp? WindowApp(LiveWindow row)
    {
        var utility = InstalledShell.SystemApps().FirstOrDefault(app => UtilityMatches(app, row));
        if (utility != null) return utility;
        var match = AppCatalog.ForWindow(row.Info.AppKey);
        return match != null && AppCatalog.AvailableInShell(match) ? match : null;
    }

    private void AddWindowPinChoice(ContextMenu menu, string key)
    {
        var choice = new MenuItem { Tag = "pin", MinHeight = 36, Visibility = Visibility.Collapsed };
        menu.Items.Add(choice);
        InstalledApp? selected = null;
        bool pinned = false;
        LiveWindow? Current() => InstalledWindows.FirstOrDefault(row => InstalledKey(row) == key);
        menu.Opened += async (_, _) =>
        {
            choice.Visibility = Visibility.Collapsed;
            selected = null;
            if (Current() is not { } row) return;
            if (row.AppUserModelId != null && WindowApp(row) == null)
                await AppCatalog.GetAsync(CancellationToken.None);
            if (!menu.IsOpen || !IsInstalledTarget(row) || WindowApp(row) is not { } app) return;
            selected = app;
            pinned = _installedPins.Contains(app.Id);
            choice.Header = pinned ? "Unpin from taskbar" : "Pin to taskbar for this session";
            choice.Visibility = Visibility.Visible;
        };
        choice.Click += (_, _) =>
        {
            if (selected == null || Current() is not { } row || !IsInstalledTarget(row) || WindowApp(row) != selected) return;
            ChangeWindowPin(selected, !pinned);
        };
    }

    private void ChangeWindowPin(InstalledApp app, bool pin)
    {
        if (!ReplacementActive) return;
        bool changed = pin ? _installedPins.Add(app.Id) : _installedPins.Remove(app.Id);
        if (!changed) return;
        InstalledPinChanged(app, pin);
        (Tool("apps") as ShellInstalledView)?.RefreshPins();
    }

    partial void InstalledPinChanged(InstalledApp app, bool pinned)
    {
        if (!_replacement || _closing) return;
        if (pinned) _windowPins[app.Id] = (app, PinnedLauncher(app));
        else _windowPins.Remove(app.Id);
        RefreshWindowButtons(InstalledTargets());
        AdaptDock(Home.ActualWidth > 0 ? Home.ActualWidth : Width);
    }

    private Button PinnedLauncher(InstalledApp app)
    {
        var unpin = new MenuItem { Header = "Unpin from taskbar", MinHeight = 36 };
        unpin.Click += (_, _) => ChangeWindowPin(app, false);
        var button = new Button
        {
            Style = (Style)FindResource("DockAction"), Width = WindowButtonWidth,
            Tag = "pin:" + app.Id, Padding = new Thickness(4,0,4,0), TabIndex = 6,
            Content = new StartIcon { IconKey = AppCatalog.IconFor(app.Id), Fallback = SwitchIcon(app.Glyph) },
            ToolTip = "Open " + app.Name,
            ContextMenu = new ContextMenu { Background = Theme.Card, Foreground = Theme.Ink, Items = { unpin } }
        };
        AddMoveChoices(button,button.ContextMenu);
        AutomationProperties.SetName(button, "Open " + app.Name);
        AutomationProperties.SetHelpText(button, "Drag or use Ctrl+Shift+Left/Right to reorder.");
        AutomationProperties.SetItemStatus(button, "Pinned for this session");
        button.Click += (_, _) =>
        {
            if (!ReplacementActive || !_installedPins.Contains(app.Id) || button.Parent == null) return;
            CloseStart();
            CloseTray();
            if (!LaunchInstalled(app)) ShowAppNotice("Couldn’t open this pin. Refresh Installed apps.");
        };
        return button;
    }

    // Replace a closed-app launcher with its first verified window in the
    // same position. Additional windows stay individually reachable.
    private void ArrangeWindowPins(StackPanel strip, Dictionary<string, Button> existing,
        Dictionary<string, LiveWindow> apps)
    {
        var next = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (var (app, launcher) in _windowPins.Values)
        {
            string? identity = AppCatalog.WindowKey(app);
            string slot = (string)launcher.Tag;
            var match = apps.FirstOrDefault(pair => !next.ContainsKey(pair.Key) &&
                (pair.Value.Info.AppKey == identity || UtilityMatches(app, pair.Value)));
            if (match.Key == null)
            {
                existing.Remove(slot);
                if (launcher.Parent == null) strip.Children.Add(launcher);
            }
            else
            {
                next.Add(match.Key,slot);
                if (InstalledIcons.Get(match.Value) is { } icon)
                    launcher.Content = new Image { Width = 26, Height = 26, Source = icon };
            }
        }
        // Keep the visual position through pin/unpin, close and relaunch.
        for (int i=0; i<_dockOrder.Count; i++)
        {
            string key=_dockOrder[i];
            if (next.TryGetValue(key,out var pin) && !_dockOrder.Contains(pin))
                _dockOrder[i]=pin;
            else if (key.StartsWith("pin:",StringComparison.Ordinal) && !_windowPins.ContainsKey(key[4..]))
            {
                var old=_livePinSlots.FirstOrDefault(p=>p.Value==key);
                if (old.Key!=null && apps.ContainsKey(old.Key)) _dockOrder[i]=old.Key;
            }
        }
        _livePinSlots.Clear();
        foreach (var pair in next) _livePinSlots.Add(pair.Key,pair.Value);
    }
}
