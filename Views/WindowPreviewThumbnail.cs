using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Daybreak;

// DWM composites directly into the destination HWND. The caller leaves an
// icon or text behind the slot for windows that decline live thumbnails.
internal sealed class WindowPreviewThumbnail : IDisposable
{
    private readonly FrameworkElement _slot;
    private readonly Window _destination;
    private readonly nint _source;
    private readonly uint _pid;
    private nint _thumbnail;
    private Bounds _last;
    internal bool Live => _thumbnail != 0;

    private WindowPreviewThumbnail(FrameworkElement slot, Window destination, nint source, uint pid, nint thumbnail)
    {
        _slot = slot;
        _destination = destination;
        _source = source;
        _pid = pid;
        _thumbnail = thumbnail;
        slot.Unloaded += Unloaded;
        slot.IsVisibleChanged += VisibilityChanged;
        slot.SizeChanged += Resized;
        destination.LocationChanged += Moved;
        destination.Closed += Closed;
    }

    internal static WindowPreviewThumbnail? Attach(FrameworkElement slot, LiveWindow source, bool privacy) =>
        privacy || source.Info.State == "Minimized" ? null : Attach(slot, source.Handle, source.ProcessId);

    internal static WindowPreviewThumbnail? Attach(FrameworkElement slot, nint source, uint pid)
    {
        if (!slot.IsVisible || Window.GetWindow(slot) is not { IsVisible: true } destination ||
            !Visible(source, pid)) return null;
        nint target = new WindowInteropHelper(destination).Handle;
        if (target == 0 || target == source ||
            DwmRegisterThumbnail(target, source, out var thumbnail) != 0 || thumbnail == 0) return null;
        var preview = new WindowPreviewThumbnail(slot, destination, source, pid, thumbnail);
        preview.Refresh();
        return preview.Live ? preview : null;
    }

    private static bool Visible(nint source, uint pid) => source != 0 && pid > 0 &&
        GetWindowThreadProcessId(source, out uint actual) != 0 && actual == pid &&
        IsWindowVisible(source) && !IsIconic(source) &&
        DwmGetWindowAttribute(source, 14, out uint cloaked, sizeof(uint)) == 0 && cloaked == 0 &&
        !(GetWindowDisplayAffinity(source, out uint affinity) && affinity != 0);

    // WPF arranges in device-independent units. DWM requires physical pixels
    // relative to the destination's client origin, even on a secondary screen.
    internal void Refresh()
    {
        if (!Live) return;
        try
        {
            if (!_slot.IsVisible || !_destination.IsVisible || !Visible(_source, _pid) ||
                DwmQueryThumbnailSourceSize(_thumbnail, out var size) != 0 || size.X <= 0 || size.Y <= 0 ||
                PresentationSource.FromVisual(_slot) is not HwndSource { CompositionTarget: { } surface, RootVisual: { } root } ||
                !root.IsAncestorOf(_slot))
            {
                Dispose();
                return;
            }

            var box = _slot.TransformToAncestor(root).TransformBounds(new Rect(_slot.RenderSize));
            var pixels = new MatrixTransform(surface.TransformToDevice).TransformBounds(box);
            double scale = Math.Min(pixels.Width / size.X, pixels.Height / size.Y);
            int width = (int)Math.Floor(size.X * scale), height = (int)Math.Floor(size.Y * scale);
            if (width <= 0 || height <= 0) { Dispose(); return; }
            int left = (int)Math.Round(pixels.Left + (pixels.Width - width) / 2);
            int top = (int)Math.Round(pixels.Top + (pixels.Height - height) / 2);
            var bounds = new Bounds(left, top, left + width, top + height);
            if (bounds == _last) return;
            var properties = new Properties { Flags = 1 | 8, Destination = bounds, Visible = 1 };
            if (DwmUpdateThumbnailProperties(_thumbnail, ref properties) != 0) Dispose();
            else _last = bounds;
        }
        catch (InvalidOperationException) { Dispose(); } // WPF detached the visual.
    }

    private void Unloaded(object sender, RoutedEventArgs e) => Dispose();
    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) { if (!_slot.IsVisible) Dispose(); }
    private void Resized(object sender, SizeChangedEventArgs e) => Refresh();
    private void Moved(object? sender, EventArgs e) => Refresh();
    private void Closed(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        if (!Live) return;
        _slot.Unloaded -= Unloaded;
        _slot.IsVisibleChanged -= VisibilityChanged;
        _slot.SizeChanged -= Resized;
        _destination.LocationChanged -= Moved;
        _destination.Closed -= Closed;
        DwmUnregisterThumbnail(_thumbnail);
        _thumbnail = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Bounds(int Left, int Top, int Right, int Bottom);
    [StructLayout(LayoutKind.Sequential)]
    private struct Pixels { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Properties
    {
        public uint Flags;
        public Bounds Destination, Source;
        public byte Opacity;
        public int Visible, ClientOnly;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out Pixels size);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref Properties properties);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(nint thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int key, out uint value, int size);
    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(nint hwnd, out uint value);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
}
