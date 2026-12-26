using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class TrayPanel
{
    private readonly DispatcherTimer _iconTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private int _revision = -1;
    private bool _subscribed;

    private void RestoreClick(object sender, RoutedEventArgs e) => _session.Run("restore-windows-taskbar");

    private void RefreshHosted()
    {
        if (_closed || _session.NativeIcons is not { } host || ShowingAlerts) return;
        if (!_subscribed)
        {
            _iconTimer.Tick += (_, _) => RefreshHosted();
            _subscribed = true;
        }
        int revision = _session.Private() ? -2 : host.Revision;
        if (_revision == revision) return;
        _revision = revision;
        HostedIcons.Children.Clear();
        if (revision != -2)
            foreach (var app in host.Snapshot()) HostedIcons.Children.Add(IconButton(host, app));
        TrayHint.Text = revision == -2 ? "Tray apps are hidden in private display." :
            "No apps have registered yet. Restore Windows for older tray apps.";
        TrayHint.Visibility = HostedIcons.Children.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private Button IconButton(NativeTrayHost host, TrayApp app)
    {
        string title = string.IsNullOrWhiteSpace(app.Name) ? $"Tray app · {app.Process}" : app.Name;
        var button = new Button
        {
            Style = (Style)FindResource("Flat"), Background = Theme.Soft, Width = 46, Height = 42,
            Margin = new Thickness(3), HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, IsEnabled = app.Callback != 0,
            Content = app.Image != null ? new Image { Source = app.Image, Width = 21, Height = 21 } :
                new TextBlock { Text = "•", FontSize = 18, Foreground = Theme.Accent },
            ToolTip = title
        };
        AutomationProperties.SetName(button, title);
        AutomationProperties.SetHelpText(button, "Click to open. Right-click or press Shift+F10 for the app menu.");
        void Send(bool menu, bool twice = false)
        {
            if (_closed || _session.Private() || _session.NativeIcons != host || !button.IsVisible) return;
            Point point = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
            if (!host.Invoke(app, (int)point.X, (int)point.Y, menu, twice))
            {
                Feedback.Text = "The tray icon changed or its app closed. Try again.";
                return;
            }
            if (menu) Close();
        }
        button.Click += (_, _) => Send(false);
        button.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left) { e.Handled = true; Send(false, true); }
        };
        button.MouseRightButtonUp += (_, e) => { e.Handled = true; Send(true); };
        button.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Apps && !(e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) return;
            e.Handled = true;
            Send(true);
        };
        return button;
    }
}
