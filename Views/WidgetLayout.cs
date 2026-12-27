using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace Daybreak;

internal sealed record WidgetArea(string? Device, Rect Bounds)
{
    internal static Rect Restore(Rect area, Rect original, WidgetPosition? saved, Point? anchor = null)
    {
        if (saved == null) return original;
        double x = area.X + saved.X * (area.Width - original.Width);
        double y = saved.RestoreTop(original.Top, area.Top, area.Height - original.Height);
        if (anchor is Point bottomRight)
        {
            x = bottomRight.X - original.Width;
            y = bottomRight.Y - original.Height;
        }
        return Clamp(area, new Rect(new Point(x, y), original.Size));
    }

    internal static Rect Clamp(Rect area, Rect frame)
    {
        frame.Width = Math.Min(area.Width, frame.Width);
        frame.Height = Math.Min(area.Height, frame.Height);
        frame.X = Math.Clamp(frame.X, area.Left, Math.Max(area.Left, area.Right - frame.Width));
        frame.Y = Math.Clamp(frame.Y, area.Top, Math.Max(area.Top, area.Bottom - frame.Height));
        return frame;
    }

    internal WidgetPosition Remember(Rect frame) => new(
        WidgetPosition.Fraction(frame.X - Bounds.X, Bounds.Width - frame.Width),
        WidgetPosition.Fraction(frame.Y - Bounds.Y, Bounds.Height - frame.Height), Device);

    internal static WidgetArea Best(WidgetArea[] screens, Rect frame)
    {
        static double Overlap(Rect first, Rect second)
        {
            Rect intersection = Rect.Intersect(first, second);
            return intersection.IsEmpty ? 0 : intersection.Width * intersection.Height;
        }
        return screens.MaxBy(m => Overlap(m.Bounds, frame))!;
    }

    internal static WidgetArea[] Displays(Visual primary)
    {
        var screens = new List<WidgetArea> { new(null, SystemParameters.WorkArea) };
        var dpi = VisualTreeHelper.GetDpi(primary);
        foreach (var screen in Forms.Screen.AllScreens.Where(s => !s.Primary))
        {
            var bounds = screen.WorkingArea;
            if (bounds.Width < 1 || bounds.Height < 1) continue;
            screens.Add(new WidgetArea(screen.DeviceName, new Rect(bounds.X / dpi.DpiScaleX,
                bounds.Y / dpi.DpiScaleY, bounds.Width / dpi.DpiScaleX, bounds.Height / dpi.DpiScaleY)));
        }
        return screens.ToArray();
    }
}

public partial class App
{
    private WidgetArea[] _displays = [];
    private sealed record MoveSession(int Index, Rect Start, DpiScale Dpi, WidgetArea[] Screens)
    {
        internal Rect Current = Start;
    }
    private MoveSession? _move;

    private void WireMoves()
    {
        for (int i = 0; i < _board.Groups.Length; i++)
        {
            int index = i;
            _ = new WidgetDrag(_board.Groups[index], () => BeginMove(index), MoveBy, FinishMove);
        }
    }

    private WidgetArea DisplayFor(string key)
    {
        var display = _profile.Position(key)?.Display;
        return _displays.FirstOrDefault(s => s.Device == display) ?? _displays[0];
    }

    private Rect[] DesktopRects(PulseSize? size = null, Point? anchor = null)
    {
        var pulse = DisplayFor(_board.AgentTile.Name);
        var frames = _board.Placement(_area.Width, _area.Height, size, pulse.Bounds.Size);
        for (int i = 0; i < frames.Length; i++)
        {
            string key = _board.Groups[i].Name;
            frames[i].Offset(_area.X, _area.Y);
            frames[i] = WidgetArea.Restore(DisplayFor(key).Bounds, frames[i], _profile.Position(key),
                i == Board.PulseIndex ? anchor : null);
        }
        return frames;
    }

    private void OrderWidgets(int top = -1)
    {
        // Send the front widget down first. The other widgets follow it, keeping
        // every Daybreak window behind the user's open applications.
        if (Desktop)
        {
            foreach (int i in Enumerable.Range(0, _hosts.Count).OrderByDescending(i =>
                i == top ? int.MaxValue : _profile.Position(_board.Groups[i].Name)?.Layer ?? 0))
                if (_hosts[i].IsVisible) _hosts[i].SendBack();
            OrderSurfaces();
        }
        else
            for (var i = 0; i < _board.Groups.Length; i++)
                Panel.SetZIndex(_board.Groups[i], i == top ? 1000 : _profile.Position(_board.Groups[i].Name)?.Layer ?? 0);
    }

    private Rect Frame(int i)
    {
        var widget = _board.Groups[i];
        if (Desktop)
        {
            var host = _hosts[i];
            return new Rect(host.Left, host.Top, host.Width, host.Height);
        }
        return new Rect(Canvas.GetLeft(widget), Canvas.GetTop(widget),
            widget.Width * widget.LayoutTransform.Value.M11, widget.Height * widget.LayoutTransform.Value.M22);
    }

    private void BeginMove(int index)
    {
        if (_dialogOpen || _resize != null || _move != null) return;
        var widget = _board.Groups[index];
        WidgetArea[] screens = Desktop ? _displays :
            [new WidgetArea(_profile.Position(widget.Name)?.Display, new Rect(_board.RenderSize))];
        _move = new MoveSession(index, Frame(index), VisualTreeHelper.GetDpi(widget), screens);
        OrderWidgets(index);
    }

    private void MoveBy(double dx, double dy)
    {
        if (_move is not { } move || !double.IsFinite(dx) || !double.IsFinite(dy)) return;
        var next = move.Start;
        next.Offset(dx / move.Dpi.DpiScaleX, dy / move.Dpi.DpiScaleY);
        // Allow crossing the seam between monitors. Snap fully into the selected
        // work area on release, avoiding the taskbar and gaps between screens.
        if (move.Screens.Length == 1) next = WidgetArea.Clamp(move.Screens[0].Bounds, next);
        move.Current = next;
        if (Desktop)
        {
            _hosts[move.Index].Left = next.X;
            _hosts[move.Index].Top = next.Y;
        }
        else
        {
            Canvas.SetLeft(_board.Groups[move.Index], next.X);
            Canvas.SetTop(_board.Groups[move.Index], next.Y);
        }
    }

    private void FinishMove(bool cancelled)
    {
        if (_move is not { } move) return;
        _move = null;
        if (!cancelled && move.Current.Location != move.Start.Location)
        {
            var screen = WidgetArea.Best(move.Screens, move.Current);
            var widget = _board.Groups[move.Index];
            var frame = WidgetArea.Clamp(screen.Bounds, move.Current);
            var position = screen.Remember(frame);
            FrameworkElement? peer = widget == _board.CalendarTile ? _board.WeatherPanel :
                widget == _board.WeatherPanel ? _board.CalendarTile : null;
            if (peer != null)
                position = position.AlignTop(frame.Top, Frame(Array.IndexOf(_board.Groups, peer)).Top,
                    _profile.Position(peer.Name));
            Commit(_profile.WithPosition(widget.Name, position));
        }
        if (Desktop)
        {
            var frame = DesktopRects()[move.Index];
            _hosts[move.Index].Place(frame);
        }
        else _board.ArrangePreview();
        OrderWidgets();
    }
}
