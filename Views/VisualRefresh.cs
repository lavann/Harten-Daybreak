using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Daybreak;

internal static class VisualRefresh
{
    internal static ViewActivity Activity(FrameworkElement surface, bool alsoVisible = false)
    {
        var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        uint idle = GetLastInputInfo(ref input) ? unchecked((uint)Environment.TickCount - input.Tick) : 0;
        return RefreshSchedule.Mode(!alsoVisible && CoveredBy(surface, GetForegroundWindow()), idle);
    }

    // Require one visible foreground window over the whole surface. A
    // neighbouring monitor, a partial overlap and transparent overlays do
    // not qualify. Uncertain z-order falls back to the visible cadence.
    internal static bool CoveredBy(FrameworkElement surface, nint front)
    {
        if (!surface.IsVisible) return true;
        if (Window.GetWindow(surface) is not { } window || window.Topmost ||
            !surface.IsArrangeValid || surface.ActualWidth <= 0 || surface.ActualHeight <= 0 ||
            PresentationSource.FromVisual(surface) is not HwndSource source) return false;
        if (front == 0 || front == source.Handle || !IsWindowVisible(front) || IsIconic(front) ||
            (GetWindowLongW(front, -20) & 0x80020) != 0 ||
            DwmGetWindowAttribute(front, 14, out int cloaked, sizeof(int)) != 0 || cloaked != 0 ||
            DwmGetWindowAttribute(front, 9, out Rect bounds, Marshal.SizeOf<Rect>()) != 0) return false;

        Point a = surface.PointToScreen(new Point(0,0));
        Point b = surface.PointToScreen(new Point(surface.ActualWidth,surface.ActualHeight));
        if (bounds.Left > Math.Min(a.X,b.X) || bounds.Top > Math.Min(a.Y,b.Y) ||
            bounds.Right < Math.Max(a.X,b.X) || bounds.Bottom < Math.Max(a.Y,b.Y)) return false;

        // A desktop widget can sit behind hundreds of hidden windows. Avoid
        // walking that list when a foreground app owns the centre point or
        // is in a higher window band. This probe never reads the cursor.
        const int topmost = 0x8;
        int targetStyle = GetWindowLongW(source.Handle, -20);
        if ((targetStyle & topmost) != 0) return false;
        if (targetStyle != 0 && (GetWindowLongW(front, -20) & topmost) != 0) return true;
        var centre = new Pixel { X = (int)((a.X+b.X)/2), Y = (int)((a.Y+b.Y)/2) };
        if (GetAncestor(WindowFromPoint(centre), 2) == front) return true;

        nint above = source.Handle;
        for (int i=0; i<64; i++)
        {
            above = GetWindow(above, 3); // GW_HWNDPREV
            if (above == front) return true;
            if (above == 0) break;
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Tick; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Pixel { public int X, Y; }
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Pixel point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, int flag);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd,int command);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint hwnd,int index);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd,int key,out Rect value,int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd,int key,out int value,int size);
}
