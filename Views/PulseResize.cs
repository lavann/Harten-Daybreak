using System;
using System.Windows;
using System.Windows.Media;

namespace Daybreak;

public partial class App
{
    private sealed record ResizeSession(Size BasePixels, PulseSize Initial, PulseLimits Limits);
    private ResizeSession? _resize;
    private PulseSize? _dragSize;

    private void StartPulseResize()
    {
        var area = Desktop ? _area.Size : _board.RenderSize;
        if (area.Width <= 0 || area.Height <= 0) return;
        var rects = Board.Layout(area.Width, area.Height, _profile.Scale);
        var basis = rects[Board.PulseIndex];
        var dpi = VisualTreeHelper.GetDpi(_board.AgentTile);
        var pixels = new Size(basis.Width * dpi.DpiScaleX, basis.Height * dpi.DpiScaleY);
        var limits = Board.Limits(rects);
        _resize = new ResizeSession(pixels, limits.Fit(_profile.TileSize), limits);
        _dragSize = null;
    }

    private void DragPulse(double dx, double dy)
    {
        if (_resize is not { } drag || !double.IsFinite(dx) || !double.IsFinite(dy)) return;
        var next = drag.Limits.Drag(drag.Initial, dx / drag.BasePixels.Width, dy / drag.BasePixels.Height);
        if ((_dragSize ?? drag.Initial) == next) return;
        _dragSize = next;
        PlacePulse(next);
    }

    private void EndPulseResize()
    {
        if (_resize is not { } drag) return;
        _resize = null;
        if (_dragSize is { } size)
        {
            // Keep the other axis's preference even when temporarily clamped
            // by a smaller preview or a different monitor.
            SavePulseSize(new PulseSize(
                size.Width == drag.Initial.Width ? _profile.PulseWidthFactor : size.Width,
                size.Height == drag.Initial.Height ? _profile.PulseHeightFactor : size.Height));
        }
        _dragSize = null;
    }

    private void SavePulseSize(PulseSize size)
    {
        if (_profile.TileSize != size)
            Commit(_profile with { PulseWidthFactor = size.Width, PulseHeightFactor = size.Height });
        PlacePulse(_profile.TileSize);
    }

    private void PlacePulse(PulseSize size)
    {
        if (!Desktop)
        {
            _board.ArrangePreview(size);
            return;
        }
        var target = _board.Placement(_area.Width, _area.Height, size)[Board.PulseIndex];
        target.Offset(_area.X, _area.Y);
        _hosts[Board.PulseIndex].Place(target);
    }
}
