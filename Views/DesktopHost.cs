using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Daybreak;

// Four ordinary tool windows keep the unused parts of the desktop accessible.
// Explorer owns the real taskbar and desktop throughout.
internal sealed class DesktopHost : Window
{
    private readonly FrameworkElement _group;
    private bool _closing;

    internal DesktopHost(FrameworkElement group, Rect rect)
    {
        _group = group;
        Title = "Harten Daybreak";
        ShowActivated = false;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        group.LayoutTransform = Transform.Identity;
        Content = new Viewbox { Child = group, Stretch = Stretch.Uniform };
        Place(rect);
    }

    internal void Place(Rect rect)
    {
        Left = rect.Left;
        Top = rect.Top;
        Width = rect.Width;
        Height = rect.Height;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        const int exStyle = -20, tool = 0x80, noActivate = 0x08000000, transparent = 0x20;
        var flags = GetWindowLong(hwnd, exStyle) | tool | noActivate;
        if (_group is DayHeading) flags |= transparent;
        SetWindowLong(hwnd, exStyle, flags);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_closing && !Application.Current.Dispatcher.HasShutdownStarted) e.Cancel = true;
        base.OnClosing(e);
    }

    internal void Release()
    {
        _closing = true;
        ((Viewbox)Content).Child = null;
        Close();
    }

    internal void SendBack()
    {
        const uint noMove = 2, noSize = 1, noActivate = 16;
        SetWindowPos(new WindowInteropHelper(this).Handle, 1, 0, 0, 0, 0, noMove | noSize | noActivate);
    }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after,
        int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint hwnd, int index, int value);
}
