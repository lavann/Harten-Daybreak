using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Daybreak;

public partial class App
{
    private readonly DaybreakNotifications _notices = new();
    private TraySession? _classicTray;

    private void SaveQuiet(bool value)
    {
        if (_terminating || _profile.QuietNotifications == value) return;
        Commit(_profile with { QuietNotifications = value });
    }

    private void OpenClassicTray(bool alerts)
    {
        if (_classicTray == null)
        {
            _classicTray = new TraySession(_notices, false, () => SystemParameters.WorkArea,
                () => CommandBar.Services(false), action => Dispatch(action == "device-settings" ? "controls" : action),
                _ => { }, () => _profile.PulsePrivate || _profile.PrivateWindows, SaveQuiet);
            _classicTray.Closed += DisposeClassicTray;
        }
        _classicTray.Toggle(alerts);
    }

    private void DisposeClassicTray()
    {
        var session = _classicTray;
        _classicTray = null;
        session?.Dispose();
    }
}

internal sealed partial class CommandBar
{
    private TraySession? _deskTray;
    internal static IReadOnlyList<TrayLink> Services(bool commandCentre)
    {
        var services = new List<TrayLink>
        {
            new("\uE9D9", "Agent Pulse", "pulse", "Check local agent activity"),
            new("\uEA8F", "My Attention", "attention", "Review items that need your attention"),
            new("\uE8B7", "Files", "daybreak-files", "Open Daybreak Files"),
            new("\uE950", "Tasks", "tasks", "Open Daybreak Task Manager"),
            new("\uE713", "Controls", "device-settings", "Open Control Centre"),
            new("\uE765", "Keyboard", "osk", "Show the Windows On-Screen Keyboard")
        };
        if (commandCentre) services.Add(new("\uE7C4", "Taskbar", "toggle-taskbar", "Show or hide the bottom taskbar"));
        return services;
    }

    internal void AttachTray(DaybreakNotifications feed, Action<bool> saveQuiet)
    {
        _deskTray = new TraySession(feed, false, TrayArea, () =>
        {
            var items = new List<TrayLink>(Services(true));
            items[^1] = items[^1] with { Label = HasTaskbar ? "Hide taskbar" : "Show taskbar" };
            items.Add(new("\uE821", "Workspaces", "switch-work", "Switch workspace or work profile"));
            items.Add(new("\uE70B", "Note", "note", "Open your Daybreak note"));
            return items;
        }, command => Queue(command == "device-settings" ? "controls" : command),
        count => { _strip.SetUnread(count); SetTaskbarUnread(count); },
        () => _profile.PulsePrivate || _profile.PrivateWindows, saveQuiet);
        _deskTray.Closed += DelayHide;
        _deskTray.Closed += ResetTrayDevice;
        _deskTray.ReadingsChanged += state =>
            SetTaskbarStatus(state.AudioLabel, state.Network, state.Battery);
    }

    private Rect TrayArea()
    {
        if (SecondaryTrayArea() is Rect extra) return extra;
        var area = SystemParameters.WorkArea;
        if (_taskbar is { NativeLiftPixels: > 0 } bar)
            area.Height = Math.Max(1, area.Height - bar.NativeLiftPixels / System.Windows.Media.VisualTreeHelper.GetDpi(bar).DpiScaleY);
        if (AutoHide && _shown && area.Width > BarWidth)
        {
            if (!Right) area.X += BarWidth;
            area.Width -= BarWidth;
        }
        return area;
    }

    internal void ShowTray(bool alerts)
    {
        if (_closing || _deskTray == null) return;
        _switcher?.Close();
        _panel?.Close();
        if (TaskbarTrayAnchor == null) { ResetTrayDevice(); Reveal(true); }
        _collapse.Stop();
        _deskTray.Toggle(alerts, TaskbarTrayAnchor ?? _strip.TrayAnchor);
    }
}

internal sealed partial class ShellHome
{
    private readonly DaybreakNotifications _feed = new();
    private TraySession? _traySession;
    internal TraySession? Tray => _traySession;

    private void InitTray()
    {
        _traySession = new TraySession(_feed, true, TrayArea, TrayLinks, TrayAction, SetTrayUnread,
            () => !_trial && !IsActive && !_tools.Values.Any(tool => tool.IsActive));
        Loaded += (_, _) => _traySession?.Start();
        LocationChanged += (_, _) => _traySession?.Reposition();
        SizeChanged += (_, _) => _traySession?.Reposition();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) _traySession?.Pause();
            else if (IsLoaded && !_closing) _traySession?.Start();
        };
    }

    private Rect TrayArea()
    {
        if (!_trial && WindowState == WindowState.Minimized) return SystemParameters.WorkArea;
        // Use the same display coordinates as the floating or embedded taskbar.
        var point = DockFrame.PointToScreen(new Point());
        var source = PresentationSource.FromVisual(DockFrame);
        if (source?.CompositionTarget != null)
            point = source.CompositionTarget.TransformFromDevice.Transform(point);
        double height = Math.Max(1, Home.ActualHeight - 64);
        return new Rect(point.X, point.Y - Math.Max(1, height), Math.Max(1, DockFrame.ActualWidth), Math.Max(1, height));
    }

    private IReadOnlyList<TrayLink> TrayLinks()
    {
        var links = new List<TrayLink>
        {
            new("\uE8B7", "Files", "files", "Daybreak Files"),
            new("\uE9D9", "Monitor", "monitor", "System monitor"),
            new("\uE70B", "Scratchpad", "note", "Temporary notes"),
            new("\uE8EF", "Calculator", "calc", "Calculator")
        };
        if (_apps != null)
        {
            foreach (var app in _apps.Catalogue)
            {
                if (_apps.State(app.Key) is not (TrialAppState.Open or TrialAppState.Active or TrialAppState.Minimised)) continue;
                string icon = app.Key switch { "charmap" => "\uE8D2", "winver" => "\uE946", _ => "\uE70B" };
                links.Add(new(icon, app.Name, app.Key, "Switch to " + app.Name));
            }
        }
        links.Add(new("\uE72B", _trial ? "Explorer" : "Exit preview", "return", _trial ? "Return to Explorer" : "Close preview"));
        return links;
    }

    private void TrayAction(string key)
    {
        if (_closing) return;
        if (key == "return") ReturnToExplorer();
        else OpenTool(key);
    }

    private void ToggleTray(bool notifications) => _traySession?.Toggle(notifications,
        notifications ? NotificationsButton : TrayButton);
    private void CloseTray() => _traySession?.Close();
    private void DisposeTray() { _traySession?.Dispose(); _traySession = null; }
    private void PostShellNotice(string key, string title, string message, string? action = null)
    {
        if (!_closing) _feed.Post(key, title, message, action);
    }
}
