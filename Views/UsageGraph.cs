using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Daybreak;

// Each point is an actual observation. Missing counters and paused intervals leave gaps.
internal sealed class UsageGraph : Control
{
    private readonly Queue<(DateTimeOffset Time, double? Value)> _points = new();
    private DateTimeOffset _end;
    internal double Ceiling { get; set; } = 100;

    internal void Add(DateTimeOffset time, double? value)
    {
        if (time < _end) _points.Clear();
        _end = time;
        while (_points.TryPeek(out var old) && (time - old.Time).TotalSeconds > 60) _points.Dequeue();
        _points.Enqueue((time, value));
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        double width = ActualWidth - 5, height = ActualHeight - 6;
        if (width < 1 || height < 1) return;
        var grid = new Pen(Foreground, 1);
        context.PushOpacity(.15);
        for (int i = 0; i <= 2; i++)
        {
            double y = 3 + height * i / 2;
            context.DrawLine(grid, new Point(0, y), new Point(width, y));
        }
        context.Pop();
        var stroke = new Pen(Foreground, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        Point? last = null;
        foreach (var (time, value) in _points)
        {
            if (!value.HasValue) { last = null; continue; }
            var point = new Point(2 + width * (1 - (_end - time).TotalSeconds / 60),
                3 + height * (1 - Math.Clamp(value.Value / Ceiling, 0, 1)));
            if (last is Point old && point.X - old.X < width * .09)
            {
                var area = new StreamGeometry();
                using (var path = area.Open())
                {
                    path.BeginFigure(new Point(old.X, 3 + height), true, true);
                    path.LineTo(old, false, false);
                    path.LineTo(point, false, false);
                    path.LineTo(new Point(point.X, 3 + height), false, false);
                }
                context.PushOpacity(.1);
                context.DrawGeometry(Foreground, null, area);
                context.Pop();
                context.DrawLine(stroke, old, point);
            }
            last = point;
        }
        if (last is Point tip) context.DrawEllipse(Foreground, null, tip, 2.5, 2.5);
    }
}
