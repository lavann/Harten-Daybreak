using System;
using System.Windows;
using System.Windows.Media;

namespace Daybreak;

public partial class App
{
    private sealed record ResizeSession(Size BasePixels, PulseSize Initial, PulseLimits Limits, Point? Anchor);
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
        var key = _board.AgentTile.Name;
        var limits = _board.PulseRoom(rects, Desktop ? DisplayFor(key).Bounds.Size : area);
        Point? anchor = _profile.Position(key) != null ? Frame(Board.PulseIndex).BottomRight : null;
        _resize = new ResizeSession(pixels, limits.Fit(_profile.TileSize), limits, anchor);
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
        {
            var next = _profile with { PulseWidthFactor = size.Width, PulseHeightFactor = size.Height };
            var key = _board.AgentTile.Name;
            if (_profile.Position(key) is { } position)
            {
                var area = Desktop ? DisplayFor(key) : new WidgetArea(position.Display, new Rect(_board.RenderSize));
                var frame = Frame(Board.PulseIndex);
                var basis = Board.Layout(Desktop ? _area.Width : _board.ActualWidth,
                    Desktop ? _area.Height : _board.ActualHeight, _profile.Scale)[Board.PulseIndex];
                var requested = new Rect(frame.Right - basis.Width * size.Width,
                    frame.Bottom - basis.Height * size.Height, basis.Width * size.Width, basis.Height * size.Height);
                next = next.WithPosition(key, area.Remember(WidgetArea.Clamp(area.Bounds, requested)));
            }
            Commit(next);
        }
        PlacePulse(_profile.TileSize);
        if (Desktop) OrderSurfaces();
    }

    private void PlacePulse(PulseSize size)
    {
        if (!Desktop)
        {
            _board.ArrangePreview(size, _resize?.Anchor);
            return;
        }
        var target = DesktopRects(size, _resize?.Anchor)[Board.PulseIndex];
        _hosts[Board.PulseIndex].Place(target);
    }
}
