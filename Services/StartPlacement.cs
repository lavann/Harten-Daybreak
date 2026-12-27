using System;

namespace Daybreak;

// Work area and anchor must be in the same logical coordinates. The
// taskbar can temporarily sit above its reservation during Windows auto-hide.
internal readonly record struct StartPlacement(double Left, double Top, double Width, double Height)
{
    internal static StartPlacement Below(double left, double top, double right, double bottom,
        double buttonLeft, double barBottom)
    {
        var above = Above(left, -bottom, right, -top, buttonLeft, -barBottom);
        return above with { Top = -above.Top - above.Height };
    }

    internal static StartPlacement Above(double left, double top, double right, double bottom,
        double buttonLeft, double barTop)
    {
        double edge = Math.Min(bottom, barTop);
        double gap = Math.Clamp(Math.Min(right - left, edge - top) / 4, 0, 8);
        double width = Math.Min(608, Math.Max(1, right - left - 2 * gap));
        double height = Math.Min(716, Math.Max(1, edge - top - 2 * gap));
        double x = Math.Clamp(buttonLeft, left + gap, Math.Max(left + gap, right - width - gap));
        return new(x, Math.Max(top, edge - height - gap), width, height);
    }
}
