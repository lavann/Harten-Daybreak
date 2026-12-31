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
            new("\uEC4A", "Performance", "performance", "Inspect Daybreak resource use"),
            new("\uE950", "Tasks", "tasks", "Open Daybreak Task Manager"),
            new("\uE713", "Controls", "device-settings", "Open Control Centre"),
            new("\uE9D9", "Agent Pulse", "pulse", "Check local agent activity"),
            new("\uE81C", "Sessions", "sessions", "Restore apps and Files tabs"),
            new("\uE8A1", "Daily briefing", "briefing", "Review progress, blockers and decisions"),
            new("\uE9D2", "Activity", "activity", "Agent Activity and local automation"),
            new("\uEA8F", "My Attention", "attention", "Review items that need your attention"),
            new("\uE8B7", "Files", "daybreak-files", "Open Daybreak Files"),
            new("\uE765", "Keyboard", "osk", "Show the Windows On-Screen Keyboard")
        };
        if (commandCentre) services.Add(new("\uE7C4", "Taskbar", "toggle-taskbar", "Show or hide the Daybreak taskbar"));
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
        if (_taskbar is { Reserved: true, IsVisible: true } bar)
        {
            try { area = bar.TrayArea(_deskTray?.Panel is { IsLoaded: true } panel ? panel : this); }
            catch (InvalidOperationException) { }
        }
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
        if (TaskbarTrayAnchor is {} item) _deskTray.Toggle(alerts,item);
        else _deskTray.Toggle(alerts,_strip.TrayAnchor);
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
            () => _replacement ? ShellAgentProfile.PulsePrivate || ShellAgentProfile.PrivateWindows :
                !_trial && !IsActive && !_tools.Values.Any(tool => tool.IsActive));
        Loaded += (_, _) => _traySession?.Start();
        LocationChanged += (_, _) => _traySession?.Reposition();
        SizeChanged += (_, _) => _traySession?.Reposition();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) _traySession?.Pause();
            else if (IsLoaded && !_closing) _traySession?.Start();
        };
    }

    internal bool ReplacementTrayRunning => _replacement && _traySession?.NativeIcons is { Running: true };

    internal bool StartReplacementTray()
    {
        if (!_replacement || !_trial || _apps != null || _closing || !ReplacementActive || _traySession == null)
            return false;
        if (_traySession.NativeIcons != null) return ReplacementTrayRunning;
        _traySession.Close();
        var session = _traySession;
        session.NativeIcons = NativeTrayHost.StartReplacement(() => Dispatcher.InvokeAsync(() =>
        {
            if (_closing || _traySession != session || !ReplacementTrayRunning || !ReplacementActive || session.Private())
                return;
            // The fixed controls action opens the local tray. Never follow
            // an app-supplied link or execute a notification payload.
            _feed.Post("tray-activity", "Tray app activity", "An app sent a notification. Open the system tray.", "controls");
        }));
        return ReplacementTrayRunning;
    }

    internal void StopReplacementTray()
    {
        if (_traySession?.NativeIcons is not { } host) return;
        _traySession.NativeIcons = null;
        host.Dispose();
        _traySession.Close();
    }

    private Rect TrayArea()
    {
        if (!_trial && WindowState == WindowState.Minimized) return SystemParameters.WorkArea;
        // Use the same display coordinates as the floating or embedded taskbar.
        var point = Home.PointToScreen(new Point());
        var source = PresentationSource.FromVisual(Home);
        if (source?.CompositionTarget != null)
            point = source.CompositionTarget.TransformFromDevice.Transform(point);
        double header = _barStyle.Top ? TopBand.ActualHeight : 0;
        double height = Math.Max(1, Home.ActualHeight - TaskbarSlot.Height - header);
        return new Rect(point.X, point.Y + (_barStyle.Top ? TaskbarSlot.Height + header : 0),
            Math.Max(1, Home.ActualWidth), height);
    }

    private IReadOnlyList<TrayLink> TrayLinks()
    {
        var links = new List<TrayLink>
        {
            new("\uEC4A", "Performance", "performance", "Inspect Daybreak resource use"),
            new("\uE950", "Tasks", "tasks", "Open Daybreak Task Manager"),
            new("\uE713", "Controls", "device-settings", "Open Control Centre"),
            new("\uE8A1", "Daily briefing", "briefing", "Review progress, blockers and decisions"),
            new("\uE9D2", "Activity", "activity", "Agent Activity and local automation"),
            new("\uE8B7", "Files", "files", "Daybreak Files"),
            new("\uE81C", "Sessions", "sessions", "Save and restore shell windows"),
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
        else if (key == "performance") OpenTool("monitor");
        else if (key == "device-settings") OpenTool("controls");
        else OpenTool(key);
    }

    private void ToggleTray(bool notifications) => _traySession?.Toggle(notifications,
        notifications ? NotificationsButton : TrayButton);
    private void CloseTray() => _traySession?.Close();
    private void DisposeTray()
    {
        StopReplacementTray();
        _traySession?.Dispose();
        _traySession = null;
    }
    private void PostShellNotice(string key, string title, string message, string? action = null)
    {
        if (!_closing) _feed.Post(key, title, message, action);
    }
}
