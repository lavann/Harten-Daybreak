using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Daybreak;

// Each widget is a separate tool window. With a Daybreak backdrop enabled,
// the surface sits beneath them and above Explorer, without replacing it.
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
        if (group is PulseTile or DesktopSurface)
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
        if (_group is PulseTile or DesktopSurface)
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
        const int exStyle = -20, tool = 0x80, noActivate = 0x08000000;
        var flags = GetWindowLong(hwnd, exStyle) | tool | noActivate;
        SetWindowLong(hwnd, exStyle, flags);
        if (_group is DesktopSurface)
            HwndSource.FromHwnd(hwnd)?.AddHook(SurfaceMessage);
    }

    // WS_EX_NOACTIVATE alone doesn't prevent a WPF button from raising its
    // window on a click. Accept pointer input without promoting the desktop.
    private nint SurfaceMessage(nint hwnd, int message, nint w, nint l, ref bool handled)
    {
        if (message == 0x21) // WM_MOUSEACTIVATE
        {
            handled = true;
            return 3; // MA_NOACTIVATE, keep the click
        }
        if (message == 0x06 && (w & 0xffff) != 0 && !_closing)
            Dispatcher.InvokeAsync(() => { if (!_closing && IsVisible) SendBack(); });
        return 0;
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

    // Exercise the window order on private, invisible fixture windows only.
    // Windows can raise an owner on focus even if ShowActivated was false.
    internal static void ExerciseOrder()
    {
        if (!ShellTrial.Hosted) throw new InvalidOperationException();
        using var panel = new DesktopSurface(false, null, "fixture", false, false, false,
            (_, _) => { }, () => { }, () => { });
        var desktop = new DesktopHost(panel, new Rect(0,0,480,240)) { Opacity = 0 };
        var day = new DesktopHost(new TextBlock { Text = "Monday" }, new Rect(10,10,120,30)) { Opacity = 0 };
        try
        {
            day.Show();
            desktop.Show();
            day.Owner = desktop;
            day.SendBack();
            desktop.SendBack();
            var handle = new WindowInteropHelper(desktop).Handle;
            var heading = new WindowInteropHelper(day).Handle;
            if (SendMessageW(handle, 0x21, 0, 0) != 3 ||
                !SetWindowPos(handle,0,0,0,0,0,0x13))
                throw new InvalidOperationException("Desktop mouse activation changed.");
            nint peer = heading;
            for (int i = 0; peer != 0 && i < 2048; i++)
            {
                peer = GetWindow(peer, 2); // GW_HWNDNEXT
                if (peer == handle) return;
            }
            throw new InvalidOperationException("Wallpaper covered the weekday.");
        }
        finally { day.Owner = null; day.Release(); desktop.Release(); }
    }

    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint order);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint hwnd, uint message, nint w, nint l);

    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after,
        int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint hwnd, int index, int value);
}
