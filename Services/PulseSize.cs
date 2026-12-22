using System;

namespace Daybreak;

// Each axis is relative to the standard widget at the current desktop zoom.
internal readonly record struct PulseSize(double Width, double Height)
{
    internal bool Valid => Width is >= .75 and <= 2.5 && Height is >= .75 and <= 6;
}

internal readonly record struct PulseLimits(
    double FullWidth, double FullHeight, double BesideHeading, double BelowHeading)
{
    internal PulseSize Fit(PulseSize request, bool keepHeight = false)
    {
        double w = Math.Min(Math.Clamp(request.Width, .75, 2.5), FullWidth);
        double h = Math.Min(Math.Clamp(request.Height, .75, 6), FullHeight);
        // Narrow tiles can extend all the way up the side of the screen.
        // Stop the moving edge if it would run into the weekday.
        if (w > BesideHeading && h > BelowHeading)
        {
            if (keepHeight && BesideHeading >= .75) w = BesideHeading;
            else h = BelowHeading;
        }
        return new PulseSize(w, h);
    }

    internal PulseSize Drag(PulseSize initial, double dx, double dy)
    {
        // Displacement is measured from the original top-left edge, in units
        // of the original design width and height. A zero delta preserves that axis.
        var requested = new PulseSize(initial.Width - dx, initial.Height - dy);
        return Fit(requested, keepHeight: initial.Height > BelowHeading && dx != 0);
    }
}
