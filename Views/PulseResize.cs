using System;
using System.Windows;
using System.Windows.Media;

namespace Daybreak;

public partial class App
{
    private sealed record ResizeSession(Vector Diagonal, double Initial, double Maximum);
    private ResizeSession? _resize;
    private double? _dragScale;

    private void StartPulseResize()
    {
        var area = Desktop ? _area.Size : _board.RenderSize;
        if (area.Width <= 0 || area.Height <= 0) return;
        var rects = Board.Layout(area.Width, area.Height, _profile.Scale);
        var basis = rects[Board.PulseIndex];
        var dpi = VisualTreeHelper.GetDpi(_board.AgentTile);
        var diagonal = new Vector(basis.Width * dpi.DpiScaleX, basis.Height * dpi.DpiScaleY);
        double start = Board.PulseBounds(rects, _profile.PulseScale).Width / basis.Width;
        double max = Board.PulseBounds(rects, 2).Width / basis.Width;
        _resize = new ResizeSession(diagonal, start, max);
        _dragScale = null;
    }

    private void DragPulse(double dx, double dy)
    {
        if (_resize is not { } drag || !double.IsFinite(dx) || !double.IsFinite(dy)) return;
        // Project screen displacement onto the diagonal captured at drag start.
        // Recomputing it from a resizing window would feed back into the drag.
        double change = Vector.Multiply(new Vector(dx, dy), drag.Diagonal) / drag.Diagonal.LengthSquared;
        double scale = Math.Round(Math.Clamp(drag.Initial - change, .75, drag.Maximum), 2);
        if (_dragScale == scale) return;
        _dragScale = scale;
        PlacePulse(scale);
    }

    private void EndPulseResize()
    {
        if (_resize == null) return;
        _resize = null;
        if (_dragScale is double scale) SavePulseScale(scale);
        _dragScale = null;
    }

    private void SavePulseScale(double scale)
    {
        if (_profile.PulseScale != scale) Commit(_profile with { PulseScale = scale });
        PlacePulse(_profile.PulseScale);
    }

    private void PlacePulse(double scale)
    {
        if (!Desktop)
        {
            _board.ArrangePreview(scale);
            return;
        }
        var target = _board.Placement(_area.Width, _area.Height, scale)[Board.PulseIndex];
        target.Offset(_area.X, _area.Y);
        _hosts[Board.PulseIndex].Place(target);
    }
}
