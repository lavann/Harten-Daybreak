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
            Content = SwitchIcon(app.Glyph), ToolTip = "Open " + app.Name,
            ContextMenu = new ContextMenu { Background = Theme.Card, Foreground = Theme.Ink, Items = { unpin } }
        };
        AutomationProperties.SetName(button, "Open " + app.Name);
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
        int position = 0;
        foreach (var (app, launcher) in _windowPins.Values)
        {
            string? identity = AppCatalog.WindowKey(app);
            var button = strip.Children.OfType<Button>().FirstOrDefault(item =>
                apps.TryGetValue((string)item.Tag, out var row) &&
                (row.Info.AppKey == identity || UtilityMatches(app, row))) ?? launcher;
            if (button != launcher && InstalledIcons.Get(apps[(string)button.Tag]) is { } icon)
                launcher.Content = new Image { Width = 26, Height = 26, Source = icon };
            existing.Remove((string)button.Tag);
            if (strip.Children.IndexOf(button) != position)
            {
                strip.Children.Remove(button);
                strip.Children.Insert(position, button);
            }
            position++;
        }
    }
}
