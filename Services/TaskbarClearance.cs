using System;

namespace Daybreak;

// All rectangles use the same physical screen pixels. Recompute from the
// reservation each time, never from the previously displaced window.
internal static class TaskbarClearance
{
    internal const int RevealEdge = 2;

    // Explorer may stop both appbars at the work-area corner. Give only
    // our adjacent, fixed sidebar the unused space beside the bottom bar.
    // The visible bottom follows Windows auto-hide. The reservation never does.
    internal static WorkspaceBounds Join(WorkspaceBounds side, WorkspaceBounds work,
        WorkspaceBounds bottom, WorkspaceBounds visible, bool right)
    {
        if (!side.Valid || !work.Valid || !bottom.Valid || !visible.Valid ||
            side.Bottom < bottom.Top || side.Bottom > bottom.Bottom || work.Bottom != bottom.Top ||
            visible.Left != bottom.Left || visible.Width != bottom.Width ||
            visible.Bottom > bottom.Bottom || visible.Bottom <= side.Top ||
            (right ? side.Left != work.Right || bottom.Right != side.Left
                   : side.Right != work.Left || bottom.Left != side.Right))
            return side;
        return side with { Height = visible.Bottom - side.Top };
    }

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
