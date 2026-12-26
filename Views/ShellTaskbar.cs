using System;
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
    private Window? _taskbar;
    internal nint TaskbarHandle => _taskbar is { IsVisible: true } bar ? new WindowInteropHelper(bar).Handle : 0;

    private void TrayClick(object sender, RoutedEventArgs e)
    {
        if (_closing) return;
        CloseStart();
        ToggleTray(sender == NotificationsButton);
    }

    internal void SetTrayUnread(int count)
    {
        count = Math.Max(0, count);
        UnreadBadge.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        UnreadText.Text = count > 99 ? "99+" : count.ToString();
        string name = count == 0 ? "Notifications" : $"Notifications · {count} unread";
        NotificationsButton.ToolTip = name;
        AutomationProperties.SetName(NotificationsButton, name);
        AutomationProperties.SetItemStatus(NotificationsButton, $"{count} unread");
    }

    private void AdaptDock(double width)
    {
        // Keep both tray actions, the clock and every 40 DIP target available
        // at the smallest supported width, even with three native apps.
        bool stacked = width < 580;
        TrayButton.Width = stacked ? 40 : 60;
        NotificationsButton.Width = stacked ? 54 : 104;
        TrayGlyph.Visibility = TaskbarDate.Visibility = stacked ? Visibility.Collapsed : Visibility.Visible;
        TaskbarTime.FontSize = stacked ? 11.5 : 14;
        Bell.Margin = new Thickness(stacked ? 0 : 9, 0, 0, 0);
        ClockGroup.Orientation = stacked ? Orientation.Vertical : Orientation.Horizontal;

        double space = width - TrayButton.Width - NotificationsButton.Width;
        int count = _appButtons.Count;
        bool compact = space < 380 + 55 * count;
        DockFrame.Padding = new Thickness(compact ? 6 : 12, 7, compact ? 6 : 12, 7);
        foreach (var separator in DockRow.Children.OfType<Border>().Concat(AppDockItems.Children.OfType<Border>()))
            separator.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        foreach (var button in DockRow.Children.OfType<Button>().Concat(_appButtons.Values.Select(item => item.Dock)))
        {
            int inset = compact ? (button == StartButton ? 5 : 8) : 13;
            button.Padding = new Thickness(inset, 0, inset, 0);
        }

        StartLabel.Visibility = space >= 395 + 55 * count ? Visibility.Visible : Visibility.Collapsed;
        NoteLabel.Visibility = CalcLabel.Visibility = MonitorLabel.Visibility = FilesLabel.Visibility =
            space >= 700 + 165 * count ? Visibility.Visible : Visibility.Collapsed;
        foreach (var controls in _appButtons.Values)
            controls.Label.Visibility = space >= 460 + 165 * count ? Visibility.Visible : Visibility.Collapsed;
        Hint.MaxWidth = Math.Max(1, width - 50);
    }

    // The preview remains a single normal window. In the trial the reserved
    // slot still defines tool bounds, while the bar itself stays above native
    // maximised windows. Nothing registers with Explorer or changes its work area.
    private void ShowTaskbar()
    {
        if (_taskbar != null || _closing) return;
        TaskbarSlot.Child = null;
        DockFrame.PreviewMouseDown += ClickAway;
        var bar = new Window
        {
            Owner = this, Title = "Daybreak taskbar", Topmost = true, ShowActivated = false,
            Focusable = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
            WindowStartupLocation = WindowStartupLocation.Manual, ResizeMode = ResizeMode.NoResize,
            UseLayoutRounding = true, FontFamily = FontFamily, FontSize = FontSize,
            Background = Theme.Bar, Content = DockFrame
        };
        TextOptions.SetTextFormattingMode(bar, TextFormattingMode.Display);
        _taskbar = bar;
        PositionTaskbar();
        bar.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(bar).Handle;
            const int exStyle = -20, noActivate = 0x08000000, toolWindow = 0x80;
            SetWindowLongW(hwnd, exStyle, GetWindowLongW(hwnd, exStyle) | noActivate | toolWindow);
            HwndSource.FromHwnd(hwnd)!.AddHook(TaskbarMessage);
        };
        bar.Closing += (_, args) =>
        {
            if (_closing) return;
            args.Cancel = true;
            Dispatcher.InvokeAsync(ReturnToExplorer);
        };
        bar.Show();
    }

    private void PositionTaskbar()
    {
        if (_taskbar == null || _closing) return;
        _taskbar.Width = Math.Max(1, ActualWidth);
        _taskbar.Height = TaskbarSlot.Height;
        _taskbar.Left = Left;
        _taskbar.Top = Top + Math.Max(0, ActualHeight - TaskbarSlot.Height);
    }

    private void CloseTaskbar()
    {
        if (_taskbar == null) return;
        DockFrame.PreviewMouseDown -= ClickAway;
        _taskbar.Close();
        _taskbar = null;
    }

    private static nint TaskbarMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0021) return 0; // WM_MOUSEACTIVATE
        handled = true;
        return 3; // MA_NOACTIVATE. Deliver the click without taking foreground.
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SetWindowLongW(nint window, int index, int value);
}
