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
        string label=count > 99 ? "99+" : count.ToString();
        if(UnreadText.Text!=label){UnreadText.Text=label;NativeTaskbar.Changed(_taskbar);}
        string name = count == 0 ? "Notifications" : $"Notifications · {count} unread";
        NotificationsButton.ToolTip = name;
        AutomationProperties.SetName(NotificationsButton, name);
        AutomationProperties.SetItemStatus(NotificationsButton, $"{count} unread");
    }

    private void AdaptDock(double width)
    {
        NativeTaskbar.Changed(_taskbar);
        // Preserve the compact layout rules at the selected density. Large
        // bars stop growing horizontally on narrow windows.
        double scale = Math.Min(_barStyle.Height(true) / 64d, Math.Max(1, width / 520));
        if (DockFrame.LayoutTransform is not ScaleTransform previous || previous.ScaleX != scale)
            DockFrame.LayoutTransform = new ScaleTransform(scale, scale);
        Hint.MaxWidth = Math.Max(1, width - 50);
        width /= scale;
        if (_replacement)
        {
            // Collapse labels before forcing running windows into the switcher.
            int native=AppDockItems.Children.OfType<Button>().Count(IsNativeButton);
            double buttons = Math.Min(native, 6) * WindowButtonWidth;
            width -= Math.Clamp(width - 460, 0, buttons);
        }
        double extra = FitShellButtons(width);
        width -= extra;
        // Keep both tray actions, the clock and every 40 DIP target available
        // at the smallest supported width, even with three native apps.
        bool stacked = width < 580;
        int count = _appButtons.Count;
        bool edgeToEdge = width < 530;
        TrayButton.Width = stacked ? 40 : 60;
        NotificationsButton.Width = edgeToEdge ? 40 : stacked ? 54 : 104;
        TrayGlyph.Visibility = TaskbarDate.Visibility = stacked ? Visibility.Collapsed : Visibility.Visible;
        TaskbarTime.FontSize = stacked ? 11.5 : 14;
        Bell.Margin = new Thickness(stacked ? 0 : 9, 0, 0, 0);
        ClockGroup.Orientation = stacked ? Orientation.Vertical : Orientation.Horizontal;

        double space = width - TrayButton.Width - NotificationsButton.Width;
        bool compact = space < 435 + 55 * count;
        int margin = edgeToEdge ? 0 : compact ? 6 : 12;
        DockFrame.Padding = new Thickness(margin, 7, margin, 7);
        foreach (var separator in DockRow.Children.OfType<Border>().Concat(DockStart.Children.OfType<Border>()))
            separator.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        foreach (var button in DockRow.Children.OfType<Button>().Append(StartButton)
                     .Concat(new[]{NoteButton,CalcButton,MonitorButton,FilesButton}).Concat(_appButtons.Values.Select(item => item.Dock)))
        {
            int inset = compact ? (button == StartButton ? 5 : 8) : 13;
            button.Padding = new Thickness(inset, 0, inset, 0);
            button.Width = edgeToEdge || button == _switchButton ? 40 : double.NaN;
        }

        StartLabel.Visibility = space >= 450 + 55 * count ? Visibility.Visible : Visibility.Collapsed;
        NoteLabel.Visibility = CalcLabel.Visibility = MonitorLabel.Visibility = FilesLabel.Visibility =
            space >= 704 + 165 * count ? Visibility.Visible : Visibility.Collapsed;
        foreach (var controls in _appButtons.Values)
            controls.Label.Visibility = space >= 510 + 165 * count ? Visibility.Visible : Visibility.Collapsed;
    }

    // The preview remains a single normal window. In the trial the reserved
    // slot still defines tool bounds, while the bar itself stays above native
    // maximised windows. Nothing registers with Explorer or changes its work area.
    private void ShowTaskbar()
    {
        if (_taskbar != null || _closing) return;
        TaskbarSlot.Child = null;
        DockFrame.PreviewMouseDown += ClickAway;
        var bar = NewTaskbar(DockFrame);
        _taskbar = bar;
        DockFrame.ContextMenu ??= PersonaliseMenu();
        NativeTaskbar.Attach(bar,DockFrame,DockFrame.ContextMenu);
        _primaryReveal = WatchShellBar(bar);
        _primaryReveal.Apply(_barStyle.AutoHide);
        PositionTaskbar();
        bar.Show();
    }

    private Window NewTaskbar(FrameworkElement controls, bool backdrop = false)
    {
        var bar = new Window
        {
            Owner = backdrop ? null : this, Title = backdrop ? "Daybreak desktop" : "Daybreak taskbar",
            Topmost = !backdrop, ShowActivated = false,
            Focusable = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
            WindowStartupLocation = WindowStartupLocation.Manual, ResizeMode = ResizeMode.NoResize,
            UseLayoutRounding = true, FontFamily = FontFamily, FontSize = FontSize,
            Background = Theme.Bar, Content = controls
        };
        TextOptions.SetTextFormattingMode(bar, TextFormattingMode.Display);
        bar.DpiChanged += (_, _) => QueueDisplays();
        bar.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(bar).Handle;
            const int exStyle = -20, noActivate = 0x08000000, toolWindow = 0x80;
            SetWindowLongW(hwnd, exStyle, GetWindowLongW(hwnd, exStyle) | noActivate | toolWindow);
            HwndSource.FromHwnd(hwnd)!.AddHook(TaskbarMessage);
        };
        bar.Closing += (_, args) =>
        {
            if (_closing || _retiringDisplays) return;
            args.Cancel = true;
            Dispatcher.InvokeAsync(ReturnToExplorer);
        };
        return bar;
    }

    private void PositionTaskbar()
    {
        if (_taskbar == null || _closing || _displaySource != null) return;
        _taskbar.Width = Math.Max(1, ActualWidth);
        _taskbar.Height = TaskbarSlot.Height;
        _taskbar.Left = Left;
        _taskbar.Top = _barStyle.Top ? Top : Top + Math.Max(0, ActualHeight - TaskbarSlot.Height);
    }

    private void CloseTaskbar()
    {
        _primaryReveal?.Dispose();
        _primaryReveal = null;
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
