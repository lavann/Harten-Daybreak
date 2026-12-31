using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

internal sealed record TrayReadings(string Network, string Battery, int? Percent, bool? Plugged,
    AudioState? Audio, BrightnessState? Panel)
{
    internal string AudioLabel => Audio is { } audio
        ? $"{(audio.Muted ? "Muted" : "Volume")}  ·  {audio.Volume}%" : "Audio unavailable";

    internal static TrayReadings Read(bool detailed)
    {
        var (network, power, percent, ac) = ControlSystem.TrayStatus();
        return new(network, power, percent, ac, ControlDevices.ReadAudio(),
            detailed ? ControlDevices.ReadBrightness() : null);
    }
}

// A session never reads the Windows notification database. Every entry is
// supplied by Daybreak or a local system transition on this desktop.
internal sealed class TraySession : IDisposable
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly Action<string> _run;
    private readonly Action<bool>? _quiet;
    private readonly Action<int> _badge;
    private readonly Func<Rect> _bounds;
    private bool _disposed, _reading, _again, _paused;
    private FrameworkElement? _anchor;
    private BarItem? _slot;
    private Window? _banner;
    private long _bannerId;
    internal TrayPanel? Panel { get; private set; }
    internal DaybreakNotifications Feed { get; }
    internal NativeTrayHost? NativeIcons { get; set; }
    internal bool Shell { get; }
    internal Func<bool> Private { get; }
    internal Func<IReadOnlyList<TrayLink>> Links { get; }
    internal TrayReadings Current { get; private set; } = new("Checking network…", "Checking…", null, null, null, null);
    internal bool Visible => Panel?.IsVisible == true;
    internal event Action? Closed;
    internal event Action<TrayReadings>? ReadingsChanged;
    internal bool BannerVisible => _banner?.IsVisible == true;

    internal TraySession(DaybreakNotifications feed, bool shell, Func<Rect> bounds,
        Func<IReadOnlyList<TrayLink>> links, Action<string> run, Action<int> badge,
        Func<bool>? privacy = null, Action<bool>? quiet = null)
    {
        Feed = feed;
        Shell = shell;
        _bounds = bounds;
        Links = links;
        _run = run;
        _badge = badge;
        _quiet = quiet;
        Private = privacy ?? (() => false);
        feed.Changed += Changed;
        feed.Banner += ShowBanner;
        _timer.Tick += (_, _) => _ = Refresh();
        _hide.Tick += (_, _) => HideBanner();
    }

    internal void Start()
    {
        if (_disposed || _timer.IsEnabled) return;
        _paused = false;
        _badge(Feed.Unread);
        _timer.Start();
        _ = Refresh();
    }

    internal void Pause()
    {
        _paused = true;
        _timer.Stop();
        Close();
    }

    internal async Task Refresh(bool afterWrite = false)
    {
        if (_disposed || _paused) return;
        if (_reading)
        {
            _again |= afterWrite || Visible;
            return;
        }
        _reading = true;
        try
        {
            bool detailed = Visible;
            var state = await Task.Run(() => TrayReadings.Read(detailed));
            if (_disposed || _paused) return;
            Current = state;
            if (!detailed && Visible) _again = true;
            Feed.ObserveSystem(state.Network == "Unavailable" ? null : state.Network != "Offline", state.Percent, state.Plugged);
            Panel?.Present(state);
            ReadingsChanged?.Invoke(state);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (Panel != null) Panel.Feedback.Text = "Some device readings are unavailable.";
        }
        finally
        {
            _reading = false;
            if (_again && !_disposed)
            {
                _again = false;
                await Refresh();
            }
        }
    }

    internal void Toggle(bool alerts,BarItem item)=>Toggle(alerts,item.Parent,item);

    internal void Toggle(bool alerts, FrameworkElement? anchor = null,BarItem? slot=null)
    {
        if (_disposed) return;
        HideBanner();
        _anchor = anchor;
        _slot=slot;
        if (Panel is { } old)
        {
            if (alerts == old.ShowingAlerts) { Close(); return; }
            old.Select(alerts);
            Place(old);
            old.Activate();
            return;
        }
        var panel = new TrayPanel(this);
        Panel = panel;
        panel.Closed += (_, _) =>
        {
            if (Panel != panel) return;
            Panel = null;
            _anchor = null;
            _slot=null;
            Closed?.Invoke();
        };
        panel.Deactivated += (_, _) => panel.Dispatcher.InvokeAsync(() =>
        {
            if (!_disposed && Panel == panel && !panel.IsActive && (_slot?.IsMouseOver??_anchor?.IsMouseOver) != true)
                panel.Close();
        }, DispatcherPriority.Background);
        Place(panel);
        panel.Select(alerts);
        panel.Show();
        panel.Activate();
        if (alerts) panel.AlertPage.Focus(); else panel.SystemPage.Focus();
    }

    internal void Close()
    {
        Panel?.Close();
        HideBanner();
    }

    internal void Run(string action)
    {
        if (_disposed) return;
        if (action == "controls")
        {
            if (Panel == null) Toggle(false);
            else Panel.Select(false);
            return;
        }
        Close();
        _run(action);
    }

    internal void SetQuiet(bool quiet)
    {
        if (_quiet != null) _quiet(quiet);
        else Feed.Quiet = quiet;
    }

    internal void ActOn(DaybreakNotice item)
    {
        if (_disposed || !Feed.Items.Any(n => n.Id == item.Id)) return;
        Feed.MarkRead(item.Id);
        if (item.Action != null) Run(item.Action);
    }

    private void Changed()
    {
        if (_disposed) return;
        if (Feed.Quiet || !Feed.Items.Any(n => n.Id == _bannerId && !n.Read)) HideBanner();
        Panel?.DrawFeed();
        _badge(Feed.Unread);
    }

    internal void Reposition()
    {
        if (Panel != null) Place(Panel);
        if (_banner != null) Place(_banner, banner: true);
    }

    private void Place(Window view, bool banner = false)
    {
        Rect area = _bounds();
        double margin = Math.Min(10, Math.Min(area.Width, area.Height) / 10);
        view.Width = Math.Max(1, Math.Min(banner ? 350 : 394, area.Width - 2 * margin));
        view.Height = Math.Max(1, Math.Min(banner ? 112 : Shell ? 565 : 618, area.Height - 2 * margin));
        double x = area.Right - view.Width - margin;
        double y = area.Bottom - view.Height - margin;
        if (!banner && _anchor is { IsVisible: true } anchor && PresentationSource.FromVisual(anchor) is { } source)
        {
            var position = source.CompositionTarget.TransformFromDevice.Transform(_slot is { IsVisible:true } b?b.PointToScreen(default):anchor.PointToScreen(default));
            if (position.X < area.Left + 65) x = area.Left + margin;
            if (position.Y < area.Bottom - 70)
                y = Math.Clamp(position.Y + (_slot is {IsVisible:true}?_slot.ActualHeight:anchor.ActualHeight) - view.Height, area.Top + margin, Math.Max(area.Top + margin, y));
        }
        view.Left = x;
        view.Top = y;
    }

    private void HideBanner()
    {
        _hide.Stop();
        var window = _banner;
        _banner = null;
        _bannerId = 0;
        window?.Close();
    }

    private void ShowBanner(DaybreakNotice item)
    {
        // Tool launches and exits update the shell log without covering the
        // window the user just opened. Respect full-screen desktop activity.
        if (_disposed || _paused || Visible || Private() || item.Key.StartsWith("tool-", StringComparison.Ordinal) ||
            (item.Key.StartsWith("app-", StringComparison.Ordinal) && item.Key != "app-notice") ||
            (!Shell && SHQueryUserNotificationState(out int state) == 0 && state != 5)) return;
        HideBanner();
        var view = new Window
        {
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.Manual,
            Title = "Daybreak notification", Background = Theme.Card, Foreground = Theme.Ink,
            FontFamily = new FontFamily("Segoe UI"), FontSize = 14, UseLayoutRounding = true
        };
        var dismiss = new Button
        {
            Content = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            Style = view.TryFindResource("Flat") as Style, Height = 38, Width = 38,
            VerticalAlignment = VerticalAlignment.Top, ToolTip = "Hide banner",
            VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center
        };
        dismiss.Click += (_, _) => HideBanner();
        AutomationProperties.SetName(dismiss, "Hide banner");
        DockPanel.SetDock(dismiss, Dock.Right);
        var details = new StackPanel { Children =
        {
            new TextBlock { Text = "DAYBREAK", Foreground = Theme.Accent, FontSize = 11, FontWeight = FontWeights.Bold },
            new TextBlock { Text = item.Title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 3) },
            new TextBlock { Text = item.Message, Foreground = Theme.Muted, FontSize = 13, TextWrapping = TextWrapping.Wrap,
                MaxHeight = 38, TextTrimming = TextTrimming.CharacterEllipsis }
        } };
        var open = new Button { Content = details, Style = view.TryFindResource("Flat") as Style,
            Padding = new Thickness(14, 11, 1, 8), ToolTip = "Open notifications" };
        AutomationProperties.SetName(open, item.Title + ". " + item.Message);
        open.Click += (_, _) => Toggle(true);
        view.Content = new Border { BorderBrush = Theme.Accent, BorderThickness = new Thickness(4, 0, 0, 0),
            Child = new DockPanel { Children = { dismiss, open } } };
        _banner = view;
        _bannerId = item.Id;
        Place(view, banner: true);
        view.Show();
        _hide.Start();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        Feed.Changed -= Changed;
        Feed.Banner -= ShowBanner;
        Close();
    }

    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
}
