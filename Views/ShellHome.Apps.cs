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
        Border Mark, MenuItem Close, string Description);

    private readonly Dictionary<string, AppControls> _appButtons = new(StringComparer.Ordinal);
    private TrialApps? _apps;
    private long _noticeUntil;

    internal Button AppStart(string key) => _appButtons[key].Start;
    internal Button AppDock(string key) => _appButtons[key].Dock;
    private bool HasVisibleApp => _apps != null && _appButtons.Keys.Any(key =>
        _apps.State(key) is TrialAppState.Active or TrialAppState.Open);

    private IEnumerable<string> RunningApps() => _appButtons.Keys.Where(key =>
        _apps?.State(key) is TrialAppState.Active or TrialAppState.Open or TrialAppState.Minimised);

    internal void AttachApps(TrialApps apps)
    {
        if (!_trial || _apps != null || _closing) throw new InvalidOperationException();
        _apps = apps;
        foreach (var app in apps.Catalogue)
        {
            int index = Keys.Length + _appButtons.Count + 1;
            _appButtons.Add(app.Key, AddApp(app, index));
        }
        AppDockItems.Visibility = AppMenuItems.Visibility = _appButtons.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
        HomeButton.TabIndex = Keys.Length + _appButtons.Count + 1;
        MetricsButton.TabIndex = HomeButton.TabIndex + 1;
        ReturnButton.TabIndex = HomeButton.TabIndex + 2;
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
        if (_apps == null) return;
        _apps.Changed -= RefreshApps;
        _apps.Notice -= ShowAppNotice;
        Activated -= LowerDesktop;
        _apps = null;
    }

    // A click on the full-screen shell can otherwise cover every independent
    // application. Move only our own backdrop, without claiming input focus.
    private void LowerDesktop(object? sender, EventArgs args)
    {
        if (!_closing && HasVisibleApp)
            SetWindowPos(new WindowInteropHelper(this).Handle, 1, 0, 0, 0, 0, 0x13); // HWND_BOTTOM, NOSIZE | NOMOVE | NOACTIVATE
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    private void AdaptDock(double width)
    {
        // Compress padding last so even nine buttons fit on a 480 DIP console.
        bool compact = width < 540 && _appButtons.Count == 3;
        foreach (var button in DockRow.Children.OfType<Button>().Concat(_appButtons.Values.Select(item => item.Dock)))
            button.Padding = new Thickness(compact ? 9 : 13, 0, compact ? 9 : 13, 0);
        StartLabel.Visibility = width < 590 && _appButtons.Count >= 2 ? Visibility.Collapsed : Visibility.Visible;
        bool allLabels = width >= 700 + 165 * _appButtons.Count;
        NoteLabel.Visibility = CalcLabel.Visibility = MonitorLabel.Visibility = FilesLabel.Visibility =
            allLabels ? Visibility.Visible : Visibility.Collapsed;
        foreach (var controls in _appButtons.Values)
            controls.Label.Visibility = width >= 460 + 165 * _appButtons.Count
                ? Visibility.Visible : Visibility.Collapsed;
        Hint.MaxWidth = Math.Max(1, width - 50);
    }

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
        var close = new MenuItem { Header = $"Close {app.Name}", MinHeight = 40 };
        close.Click += (_, _) => CloseApp(app.Key);
        var dock = new Button
        {
            Tag = app.Key, TabIndex = index, Style = (Style)FindResource("DockAction"),
            ContextMenu = new ContextMenu { Background = Theme.Card, Foreground = Theme.Ink, Items = { close } },
            Content = new Grid
            {
                Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { glyph, label } }, mark }
            }
        };
        dock.Click += DockClick;
        AppDockItems.Children.Add(dock);
        return new(start, dock, label, status, mark, close, description);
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
            buttons.Close.IsEnabled = open && !busy;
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
        _noticeUntil = Environment.TickCount64 + 5000;
        Hint.Text = text;
        Hint.ToolTip = text;
        Hint.Foreground = Theme.BarWarm;
    }
}
