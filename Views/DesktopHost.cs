using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Daybreak;

// Separate tool windows keep the unused parts of the desktop accessible.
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
        if (group is PulseTile)
        {
            // Give the scroll viewer the actual client area. A Viewbox would
            // change the text scale as the window's aspect ratio changes.
            Content = group;
        }
        else
        {
            group.LayoutTransform = Transform.Identity;
            Content = new Viewbox { Child = group, Stretch = Stretch.Uniform };
        }
        Place(rect);
    }

    internal void Place(Rect rect)
    {
        if (_group is PulseTile)
        {
            // Anchor and size in whole device pixels so a DPI conversion on
            // window creation can't introduce a one-pixel jump after a drag.
            var dpi = VisualTreeHelper.GetDpi(this);
            var w = Math.Round(rect.Width * dpi.DpiScaleX);
            var h = Math.Round(rect.Height * dpi.DpiScaleY);
            rect = new Rect((Math.Round(rect.Right * dpi.DpiScaleX) - w) / dpi.DpiScaleX,
                            (Math.Round(rect.Bottom * dpi.DpiScaleY) - h) / dpi.DpiScaleY,
                            w / dpi.DpiScaleX, h / dpi.DpiScaleY);
        }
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
        if (Content is Viewbox container) container.Child = null;
        else Content = null;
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
