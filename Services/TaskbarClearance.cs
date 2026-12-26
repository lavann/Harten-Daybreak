using System;

namespace Daybreak;

// All rectangles use the same physical screen pixels. Recompute from the
// reservation each time, never from the previously displaced window.
internal static class TaskbarClearance
{
    internal const int RevealEdge = 2;

    internal static WorkspaceBounds Resolve(WorkspaceBounds reserved, WorkspaceBounds monitor,
        WorkspaceBounds? native, bool automatic)
    {
        if (!automatic || !reserved.Valid || !monitor.Valid) return reserved;
        int edge = monitor.Bottom - RevealEdge;
        int bottom = Math.Min(reserved.Bottom, edge);
        if (bottom <= reserved.Top) return reserved;
        var resting = reserved with { Height = bottom - reserved.Top };
        if (native is not { Valid: true } tray ||
            tray.Right <= reserved.Left || tray.Left >= reserved.Right ||
            tray.Bottom < edge || tray.Top >= bottom || tray.Top - reserved.Height < monitor.Top)
            return resting;

        // While Windows is visible, fit the full-height bar directly above
        // it. Explorer's work area and our AppBar reservation stay unchanged.
        return reserved with { Top = tray.Top - reserved.Height };
    }
}
