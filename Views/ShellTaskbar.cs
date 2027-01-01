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
    internal BarItem StartButton {get;} = new("search","Start","","Start",48){LabelWidth=44,LabelThreshold=620,Shortcut="Ctrl+Space"};
    internal BarItem FilesButton {get;} = new("files","Daybreak Files","\uE8B7","Files"){LabelWidth=45,Shortcut="Ctrl+4"};
    internal BarItem NoteButton {get;} = new("note","Scratchpad","\uE70B","Scratchpad"){LabelWidth=92,Shortcut="Ctrl+1"};
    internal BarItem CalcButton {get;} = new("calc","Calculator","\uE8EF","Calculator"){LabelWidth=88,Shortcut="Ctrl+2"};
    internal BarItem MonitorButton {get;} = new("monitor","Performance","\uE9D9","Monitor"){LabelWidth=68,Shortcut="Ctrl+3"};
    internal BarItem ArrangeButton {get;} = new("arrange","Arrange windows","\uE89F"){Shortcut="Ctrl+Shift+A"};
    internal BarItem HomeButton {get;} = new("home","Minimise all Daybreak tools","\uE80F");
    internal BarItem TrayButton {get;} = new("tray","System tray","\uE70E");
    internal BarItem NotificationsButton {get;} = new("notifications-clock","Notifications","","—",46){LabelThreshold=570,LabelWidth=62};

    private void CreateDock()
    {
        DockFrame.Shell=true;
        StartButton.Icon=TaskbarSurface.Logo;
        StartButton.Click+=StartClick;
        DockFrame.Leading.Add(StartButton);
        NoteButton.Ink=FilesButton.Ink=Theme.BarWarm;
        CalcButton.Ink=ArrangeButton.Ink=Theme.BarCool;
        MonitorButton.Ink=Theme.BarAccent;
        foreach(var item in new[]{NoteButton,CalcButton,MonitorButton,FilesButton})
        {
            item.Click+=DockClick;
            DockFrame.Add(item);
        }
        ArrangeButton.Click+=ArrangeClick;
        HomeButton.Click+=MinimiseAll;
        TrayButton.Click+=TrayClick;
        NotificationsButton.CalendarMenu();
        NotificationsButton.Click+=TrayClick;
        DockFrame.Trailing.AddRange([ArrangeButton,HomeButton,TrayButton,NotificationsButton]);
        DockFrame.Sync();
    }

    internal void SetTrayUnread(int count)
    {
        count=Math.Max(0,count);
        string label=count==0?"":count>99?"99+":count.ToString();
        if(NotificationsButton.Badge==label)return;
        NotificationsButton.Badge=label;
        NotificationsButton.Describe(count==0?"Notifications":$"Notifications · {count} unread");
        NotificationsButton.Status=$"{count} unread";
        DockFrame.InvalidateBar();
    }

    private void AdaptDock(double width)
    {
        DockFrame.Density=Math.Min(_barStyle.Height(true)/64d,Math.Max(1,width/520));
        Hint.MaxWidth=Math.Max(1,width-50);
        if(_switchButton!=null)_switchButton.Visible=width/DockFrame.Density>=540||_appButtons.Count<3;
        DockFrame.Sync();
    }
    // The preview remains a single normal window. In the trial the reserved
    // slot still defines tool bounds, while the bar itself stays above native
    // maximised windows. Nothing registers with Explorer or changes its work area.
    private void ShowTaskbar()
    {
        if (_taskbar != null || _closing) return;
        TaskbarSlot.Children.Remove(DockFrame);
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
