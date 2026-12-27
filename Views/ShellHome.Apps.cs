using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class ShellHome
{
    private sealed record AppControls(Button Start, Button Dock, TextBlock Label, TextBlock Status,
        Border Mark, string Description)
    {
        internal bool Ready;
    }

    private readonly Dictionary<string, AppControls> _appButtons = new(StringComparer.Ordinal);
    private TrialApps? _apps;
    private long _noticeUntil;

    internal Button AppStart(string key) => _appButtons[key].Start;
    internal Button AppDock(string key) => _appButtons[key].Dock;
    private bool HasVisibleApp => _replacement
        ? InstalledWindows.Any(row => row.Info.State != "Minimized")
        : _apps != null && _appButtons.Keys.Any(key =>
            _apps.State(key) is TrialAppState.Active or TrialAppState.Open);

    private IEnumerable<string> RunningApps() => _appButtons.Keys.Where(key =>
        _apps?.State(key) is TrialAppState.Active or TrialAppState.Open or TrialAppState.Minimised);

    private void CycleTools()
    {
        var apps = _replacement ? InstalledTargets().ToArray() : [];
        var open = Keys.Concat(ExtraKeys).Where(_tools.ContainsKey).Concat(RunningApps())
            .Concat(apps.Select(row => row.Key)).ToArray();
        if (open.Length == 0) return;
        string next = open[(Array.IndexOf(open, _front) + 1) % open.Length];
        if (apps.FirstOrDefault(row => row.Key == next) is { } target) SwitchTo(target);
        else OpenTool(next);
    }

    private void MinimiseInstalledWindows()
    {
        if (!_replacement || !ReplacementActive) return;
        foreach (var row in InstalledTargets().Where(row => row.State != "Minimised").ToArray())
            if (StillHere(row)) MinimiseInstalled(row);
    }

    internal void AttachApps(TrialApps apps)
    {
        if (!_trial || _replacement || _apps != null || _closing) throw new InvalidOperationException();
        _apps = apps;
        foreach (var app in apps.Catalogue)
        {
            int index = Keys.Length + _appButtons.Count + 1;
            _appButtons.Add(app.Key, AddApp(app, index));
        }
        AppDockItems.Visibility = AppMenuItems.Visibility = _appButtons.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
        ArrangeButton.TabIndex = Keys.Length + _appButtons.Count + 1;
        HomeButton.TabIndex = ArrangeButton.TabIndex + 1;
        TrayButton.TabIndex = HomeButton.TabIndex + 1;
        NotificationsButton.TabIndex = HomeButton.TabIndex + 2;
        MetricsButton.TabIndex = HomeButton.TabIndex + 3;
        ReturnButton.TabIndex = HomeButton.TabIndex + 4;
        HomeButton.ToolTip = "Minimise all tools and apps";
        AutomationProperties.SetName(HomeButton, "Minimise all tools and apps");
        SwitchHint.Text = "Ctrl+Tab in Daybreak switches tools and apps";
        apps.Changed += RefreshApps;
        apps.Notice += ShowAppNotice;
        Activated += LowerDesktop;
        AdaptDock(Home.ActualWidth);
        RefreshApps();
    }

    private void DetachApps()
    {
        Activated -= LowerDesktop;
        if (_apps == null) return;
        _apps.Changed -= RefreshApps;
        _apps.Notice -= ShowAppNotice;
        _apps = null;
    }

    // A click on the full-screen shell can otherwise cover every independent
    // application. Move only our own backdrop, without claiming input focus.
    private void LowerDesktop(object? sender, EventArgs args)
    {
        // The installed shell can gain focus before its first scan or while
        // a new app is starting. Never let its desktop obscure another app.
        if (_closing || (!_replacement && !HasVisibleApp)) return;
        SetWindowPos(new WindowInteropHelper(this).Handle, 1, 0, 0, 0, 0, 0x13); // HWND_BOTTOM, NOSIZE | NOMOVE | NOACTIVATE
        if (TaskbarHandle != 0)
            SetWindowPos(TaskbarHandle, -1, 0, 0, 0, 0, 0x213); // HWND_TOPMOST, also NOOWNERZORDER
        foreach (var display in _companions.Values)
            SetWindowPos(new WindowInteropHelper(display.Bar).Handle, -1, 0, 0, 0, 0, 0x213);
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    private AppControls AddApp(TrialApp app, int index)
    {
        var (symbol, description, colour) = app.Key switch
        {
            "charmap" => ("\uE8D2", "Browse and copy symbols", Theme.BarCool),
            "winver" => ("\uE946", "Windows version and build", Theme.BarAccent),
            _ => ("\uE8A5", "Unsaved text is temporary", Theme.BarWarm)
        };
        string shortcut = $"Ctrl+{index}";
        var right = new TextBlock { Text = shortcut, Style = (Style)FindResource("Muted") };
        DockPanel.SetDock(right, Dock.Right);
        var status = new TextBlock { Text = description, Style = (Style)FindResource("Muted") };
        var start = new Button
        {
            Style = (Style)FindResource("MenuTool"), Tag = app.Key,
            Content = new DockPanel
            {
                Children =
                {
                    right,
                    new TextBlock { Text = symbol, Style = (Style)FindResource("MenuGlyph") },
                    new StackPanel
                    {
                        Children = { new TextBlock { Text = app.Name, FontWeight = FontWeights.SemiBold }, status }
                    }
                }
            }
        };
        AutomationProperties.SetName(start, $"Open {app.Name}");
        AutomationProperties.SetAcceleratorKey(start, shortcut);
        AppMenuItems.Children.Add(start);

        var label = new TextBlock { Text = app.Name, Style = (Style)FindResource("DockText") };
        var glyph = new TextBlock
        {
            Text = symbol, Style = (Style)FindResource("MenuGlyph"), Width = 24,
            TextAlignment = TextAlignment.Center, Foreground = colour
        };
        var mark = new Border { Style = (Style)FindResource("BarMark") };
        var dock = new Button
        {
            Tag = app.Key, TabIndex = index, Style = (Style)FindResource("DockAction"),
            Content = new Grid
            {
                Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { glyph, label } }, mark }
            }
        };
        dock.Click += DockClick;
        AppDockItems.Children.Add(dock);
        WireSwitchButton(dock, app.Key, app.Name);
        start.ContextMenu = dock.ContextMenu;
        _pinned.Add(app.Key);
        return new(start, dock, label, status, mark, description);
    }

    internal void CloseApp(string key)
    {
        if (!_closing && _appButtons.ContainsKey(key)) _apps?.Close(key);
    }

    // Clicking our dock can give the backdrop foreground before the click
    // event arrives. Keep the action and tooltip consistent for that window.
    private bool MinimiseOnClick(string key) =>
        _front == key && _apps?.State(key) is TrialAppState.Active or TrialAppState.Open;

    private void RefreshApps()
    {
        if (_replacement && !_closing)
        {
            _noticeUntil = 0;
            Hint.Text = "Ctrl+Space for Start   ·   Ctrl+, for shell settings";
            Hint.ToolTip = null;
            Hint.Foreground = Brushes.White;
            return;
        }
        if (_apps == null || _closing) return;
        var selected = _appButtons.Keys.FirstOrDefault(key => _apps.State(key) == TrialAppState.Active);
        if (selected != null) _front = selected;
        else if (_front != null && _appButtons.ContainsKey(_front) && !MinimiseOnClick(_front)) _front = null;
        string hint = "The VM closes apps on return. Unsaved work will be lost.";
        foreach (var app in _apps.Catalogue)
        {
            var buttons = _appButtons[app.Key];
            var state = _apps.State(app.Key);
            bool active = state == TrialAppState.Active;
            bool busy = state is TrialAppState.Starting or TrialAppState.Closing;
            bool open = state != TrialAppState.Closed;
            if (!busy && open != buttons.Ready)
            {
                buttons.Ready = open;
                PostShellNotice("app-" + app.Key, app.Name + (open ? " opened" : " closed"),
                    open ? "Available on the taskbar." : "Open again from the taskbar.", app.Key);
            }
            string status = state switch
            {
                TrialAppState.Starting => "Opening…",
                TrialAppState.Closing => "Closing…",
                TrialAppState.Minimised => "Minimised",
                TrialAppState.Active => "Active",
                TrialAppState.Open => "Open",
                _ => "Closed"
            };
            string verb = state switch
            {
                TrialAppState.Closed => "Open",
                TrialAppState.Minimised => "Restore",
                _ when MinimiseOnClick(app.Key) => "Minimise",
                TrialAppState.Starting => "Opening",
                TrialAppState.Closing => "Closing",
                _ => "Switch to"
            };
            if (busy || active) hint = $"{app.Name} · {status}";
            buttons.Status.Text = open ? status : buttons.Description;
            buttons.Dock.IsEnabled = buttons.Start.IsEnabled = !busy;
            buttons.Dock.Background = active ? Theme.BarAlt : Brushes.Transparent;
            buttons.Mark.Visibility = open ? Visibility.Visible : Visibility.Hidden;
            buttons.Mark.Width = active ? 20 : 7;
            buttons.Mark.Background = active ? Theme.BarAccent : Theme.BarMuted;
            buttons.Mark.Opacity = state == TrialAppState.Minimised ? .5 : 1;
            buttons.Dock.ToolTip = $"{verb} {app.Name} · {AutomationProperties.GetAcceleratorKey(buttons.Start)} to open" +
                (open ? "\nRight-click to close" : "");
            AutomationProperties.SetName(buttons.Dock, $"{verb} {app.Name}");
            AutomationProperties.SetItemStatus(buttons.Dock, status);
            AutomationProperties.SetItemStatus(buttons.Start, status);
        }
        // A failed launch also updates the dock. Keep its explanation visible
        // across those state changes, using the existing clock for expiry.
        if (Environment.TickCount64 >= _noticeUntil)
        {
            _noticeUntil = 0;
            Hint.Text = hint;
            Hint.Foreground = Brushes.White;
            Hint.ToolTip = null;
        }
        PaintDock();
    }

    private void ShowAppNotice(string text)
    {
        if (_closing) return;
        PostShellNotice("app-notice", "Windows apps", text);
        _noticeUntil = Environment.TickCount64 + 5000;
        Hint.Text = text;
        Hint.ToolTip = text;
        Hint.Foreground = Theme.BarWarm;
    }
}
