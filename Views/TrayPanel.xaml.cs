using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed record TrayLink(string Glyph, string Label, string Action, string Description);

internal sealed partial class TrayPanel : Window
{
    private readonly TraySession _session;
    private readonly DaybreakNotifications _feed;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _writing, _closed, _iconsBusy;
    internal bool ShowingAlerts => AlertPane.Visibility == Visibility.Visible;

    internal TrayPanel(TraySession session)
    {
        _session = session;
        _feed = session.Feed;
        InitializeComponent();
        FilterNotices.TextChanged+=(_,_)=>DrawFeed();
        OnlyUnread.Click+=(_,_)=>DrawFeed();
        WindowsNotices.Visibility=session.Shell?Visibility.Collapsed:Visibility.Visible;
        Today.Text = DateTime.Now.ToString("ddd, d MMM");
        ExplorerLinks.Visibility = session.Shell || session.NativeIcons != null ? Visibility.Collapsed : Visibility.Visible;
        IconsButton.Visibility = session.Private() ? Visibility.Collapsed : Visibility.Visible;
        AppsTitle.Text = session.Shell ? "Shell apps" : "Daybreak services";
        AllClearDetail.Text = session.Shell ? "Activity on this desktop will appear here." :
            "New Daybreak notifications will appear here.";
        foreach (var link in session.Links()) AddLink(link);
        Present(session.Current);
        DrawFeed();
        SizeChanged += (_, _) =>
        {
            CheckGlyph.Visibility = ActualHeight < 270 ? Visibility.Collapsed : Visibility.Visible;
            AllClearDetail.Visibility = ActualHeight < 225 ? Visibility.Collapsed : Visibility.Visible;
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _iconTimer.Stop();
            _lifetime.Cancel();
            _lifetime.Dispose();
            Icons.Children.Clear();
            HostedIcons.Children.Clear();
        };
    }

    private void AddLink(TrayLink link)
    {
        var text = new TextBlock
        {
            Text = link.Label, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 5, 0, 0)
        };
        var tile = new Button
        {
            Style = (Style)FindResource("Flat"), Background = Theme.Card, Margin = new Thickness(2),
            Height = 56, Padding = new Thickness(4), VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = link.Description, Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = link.Glyph, Style = (Style)FindResource("Symbol"), HorizontalAlignment = HorizontalAlignment.Center },
                    text
                }
            }
        };
        AutomationProperties.SetName(tile, link.Label);
        tile.Click += (_, _) => _session.Run(link.Action);
        Links.Children.Add(tile);
    }

    internal void Select(bool alerts)
    {
        SystemPane.Visibility = alerts ? Visibility.Collapsed : Visibility.Visible;
        AlertPane.Visibility = alerts ? Visibility.Visible : Visibility.Collapsed;
        foreach (var tab in new[] { SystemPage, AlertPage })
        {
            bool selected = tab == (alerts ? AlertPage : SystemPage);
            tab.Foreground = selected ? Theme.AccentInk : Theme.Ink;
            tab.Background = selected ? Theme.Accent : Theme.Soft;
            AutomationProperties.SetItemStatus(tab, selected ? "Selected" : "");
        }
        if (alerts)
        {
            _iconTimer.Stop();
            HostedIcons.Children.Clear();
            _revision = -1;
            Icons.Children.Clear();
            AlertScroll.ScrollToTop();
            DrawFeed();
        }
        else
        {
            if (_session.NativeIcons != null)
            {
                HostedArea.Visibility = Visibility.Visible;
                RefreshHosted();
                _iconTimer.Start();
            }
            _ = _session.Refresh();
        }
        Status();
    }

    private void Status()
    {
        Feedback.Text = _feed.Quiet ? "Quiet mode is on. Banners are paused." :
            ShowingAlerts ? "Daybreak history · This session only" : "Updated locally · Select the moon to pause banners";
    }

    private void ShortcutClick(object sender,RoutedEventArgs e)
    {
        if(sender is not Button {Tag:string key} || (_session.Shell && key=="notifications"))return;
        if(SystemTray.Request(key)){if(key=="notifications")Close();}
        else MessageBox.Show(this,"Release modifier keys and try again.","System shortcut");
    }

    internal void DrawFeed()
    {
        int count = _feed.Unread;
        Count.Text = count.ToString();
        AutomationProperties.SetName(AlertPage, $"Notifications · {count} unread");
        Unread.Text = $"{count} unread";
        ReadButton.IsEnabled = count != 0;
        ClearButton.IsEnabled = _feed.Items.Count > 0;
        ReadActions.Visibility = _feed.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        QuietButton.Content = _feed.Quiet ? "\uE706" : "\uE708";
        QuietButton.ToolTip = _feed.Quiet ? "Turn off quiet mode" : "Turn on quiet mode";
        QuietButton.Background = _feed.Quiet ? Theme.Accent : Theme.Soft;
        QuietButton.Foreground = _feed.Quiet ? Theme.AccentInk : Theme.Ink;
        Status();
        Alerts.Children.Clear();
        AllClear.Visibility = _feed.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!ShowingAlerts) return;
        Filters.Visibility=_feed.Items.Count==0?Visibility.Collapsed:Visibility.Visible;
        string filter=FilterNotices.Text.Trim();
        if(_feed.Items.Count>0 && !_feed.Items.Any(n=>(OnlyUnread.IsChecked!=true || !n.Read) &&
           (n.Title.Contains(filter,StringComparison.OrdinalIgnoreCase) || n.Message.Contains(filter,StringComparison.OrdinalIgnoreCase))))
            Alerts.Children.Add(new TextBlock{Text="No matching notifications",Margin=new Thickness(10)});
        foreach (var item in _feed.Items)
        {
            if(OnlyUnread.IsChecked==true && item.Read)continue;
            if(filter.Length>0 && !item.Title.Contains(filter,StringComparison.OrdinalIgnoreCase) &&
                !item.Message.Contains(filter,StringComparison.OrdinalIgnoreCase))continue;
            var line = new DockPanel();
            var close = new Button { Content = "\uE711", ToolTip = "Dismiss notification", Style = (Style)FindResource("Glyph"),
                Background = Brushes.Transparent, FontSize = 12, VerticalAlignment = VerticalAlignment.Top };
            close.Click += (_, _) => _feed.Dismiss(item.Id);
            DockPanel.SetDock(close, Dock.Right);
            line.Children.Add(close);
            var title = new TextBlock { Text = item.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            var body = new TextBlock { Text = item.Message, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 4), Foreground = Theme.Muted, FontSize = 13 };
            var when = new TextBlock { Text = item.Created.ToLocalTime().ToString("HH:mm") +
                (item.Action != null ? (item.Read ? "   ·   Read   ·   Open  ↗" : "   ·   Open  ↗") :
                    item.Read ? "   ·   Read" : "   ·   Mark read"),
                FontSize = 12, Foreground = item.Read ? Theme.Muted : Theme.Accent };
            var open = new Button
            {
                Content = new StackPanel { Children = { title, body, when } }, Style = (Style)FindResource("Flat"),
                Padding = new Thickness(11, 9, 3, 9), Tag = item.Id
            };
            AutomationProperties.SetName(open, $"{(item.Read ? "Read" : "Unread")} · {item.Title} · {item.Message}");
            open.Click += (_, _) => _session.ActOn(item);
            line.Children.Add(open);
            Alerts.Children.Add(new Border
            {
                Background = Theme.Card, CornerRadius = new CornerRadius(9), Margin = new Thickness(1, 0, 3, 7),
                BorderThickness = new Thickness(3, 0, 0, 0), BorderBrush = item.Read ? Theme.Line : Theme.Accent, Child = line
            });
        }
    }

    internal void Present(TrayReadings state)
    {
        Today.Text = DateTime.Now.ToString("ddd, d MMM");
        Network.Text = state.Network;
        Battery.Text = "Power  ·  " + state.Battery;
        Sound.Text = state.AudioLabel;
        MuteButton.Content = state.Audio?.Muted == true ? "\uE74F" : "\uE767";
        MuteButton.ToolTip = state.Audio?.Muted == true ? "Unmute" : "Mute";
        SoundBar.RenderTransform = new ScaleTransform((state.Audio?.Volume ?? 0) / 100d, 1);
        MuteButton.IsEnabled = !_writing && state.Audio != null;
        Softer.IsEnabled = !_writing && state.Audio?.Volume > 0;
        Louder.IsEnabled = !_writing && state.Audio?.Volume < 100;
        LightRow.Visibility = state.Panel == null ? Visibility.Collapsed : Visibility.Visible;
        if (state.Panel is { } panel)
        {
            Light.Text = $"Brightness  ·  {panel.Brightness}%";
            LightBar.RenderTransform = new ScaleTransform(panel.Brightness / 100d, 1);
            Brighter.IsEnabled = !_writing && panel.Levels.Any(level => level > panel.Brightness);
            Dimmer.IsEnabled = !_writing && panel.Levels.Any(level => level < panel.Brightness);
        }
    }

    // The device adapter checks the original endpoint and verifies the result.
    private async Task Apply(Func<bool> change)
    {
        if (_closed || _writing) return;
        _writing = true;
        Present(_session.Current);
        bool success = await Task.Run(change);
        if (_closed) return;
        await _session.Refresh(afterWrite: true);
        if (_closed) return;
        _writing = false;
        Present(_session.Current);
        Feedback.Text = success ? "Setting updated." : "The device changed or Windows declined the update.";
    }
    private void Volume(int delta)
    {
        if (_session.Current.Audio is { } audio)
            _ = Apply(() => ControlDevices.SetVolume(audio.DeviceId, Math.Clamp(audio.Volume + delta, 0, 100)));
    }
    private void LightLevel(int delta)
    {
        if (_session.Current.Panel is not { } panel) return;
        var next = panel.Levels.Where(level => delta > 0 ? level > panel.Brightness : level < panel.Brightness)
            .OrderBy(level => Math.Abs(level - panel.Brightness - delta)).ToArray();
        if (next.Length > 0) _ = Apply(() => ControlDevices.SetBrightness(panel.DeviceId, next[0]));
    }
    private void MuteClick(object sender, RoutedEventArgs e)
    {
        if (_session.Current.Audio is { } audio) _ = Apply(() => ControlDevices.SetMute(audio.DeviceId, !audio.Muted));
    }
    private void SofterClick(object sender, RoutedEventArgs e) => Volume(-5);
    private void LouderClick(object sender, RoutedEventArgs e) => Volume(5);
    private void BrighterClick(object sender, RoutedEventArgs e) => LightLevel(10);
    private void DimmerClick(object sender, RoutedEventArgs e) => LightLevel(-10);
    private void SystemClick(object sender, RoutedEventArgs e) => Select(false);
    private void AlertClick(object sender, RoutedEventArgs e) => Select(true);
    private void ToggleQuiet(object sender, RoutedEventArgs e) => _session.SetQuiet(!_feed.Quiet);
    private void ReadClick(object sender, RoutedEventArgs e) => _feed.MarkAllRead();
    private void ClearClick(object sender, RoutedEventArgs e) => _feed.Clear();
    private void DismissClick(object sender, RoutedEventArgs e) => Close();
    private void RefreshClick(object sender, RoutedEventArgs e) => _ = _session.Refresh();

    private void WindowsClick(object sender, RoutedEventArgs e)
    {
        if (SystemTray.Focus()) Close();
        else Feedback.Text = "Press Win+B to focus the Windows notification area.";
    }

    private async void IconsClick(object sender, RoutedEventArgs e)
    {
        if (_closed || _session.Shell || _session.Private() || _iconsBusy) return;
        _iconsBusy = true;
        Icons.Children.Clear();
        Feedback.Text = "Looking for Windows tray icons…";
        var token = _lifetime.Token;
        try
        {
            var icons = await Task.Run(WindowsTrayApps.Read).WaitAsync(TimeSpan.FromSeconds(3), token);
            if (_closed || _session.Private() || ShowingAlerts) return;
            foreach (var icon in icons)
            {
                var button = new Button
                {
                    Content = new TextBlock { Text = icon.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                    Style = (Style)FindResource("Action"), Margin = new Thickness(1, 3, 1, 0),
                    ToolTip = icon.Name, IsEnabled = icon.CanOpen
                };
                AutomationProperties.SetName(button, icon.Name);
                button.Click += (_, _) => OpenIcon(icon);
                Icons.Children.Add(button);
            }
            Feedback.Text = icons.Count == 0 ? "No icons exposed. Open Windows tray for all apps." :
                "Windows controls which icons can be opened here.";
            SystemPane.ScrollToEnd();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { if (!_closed) Feedback.Text = "Windows icons unavailable. Try Windows tray."; }
        finally { _iconsBusy = false; }
    }

    private async void OpenIcon(WindowsTrayEntry icon)
    {
        if (_closed || _session.Private() || _iconsBusy || ShowingAlerts || !icon.CanOpen) return;
        _iconsBusy = true;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = stop.Token;
        stop.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            bool opened = await Task.Run(() => WindowsTrayApps.Open(icon, token)).WaitAsync(token);
            if (_closed) return;
            if (opened) Close();
            else Feedback.Text = "The icon changed or is unavailable. Refresh the list.";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        { if (!_closed) Feedback.Text = "Couldn’t confirm the icon action. Check Windows tray."; }
        finally { _iconsBusy = false; }
    }

    private void HandleKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.F5) _ = _session.Refresh();
        else return;
        e.Handled = true;
    }
}
