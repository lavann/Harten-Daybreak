using System;

namespace Daybreak;

// Reserve a slim, permanent hit target in auto-hide mode. Revealing the
// controls overlays applications without resizing their work area.
internal readonly record struct TaskbarStyle(bool Top, string Size, bool AutoHide)
{
    internal const int Grip = 6;
    internal int Height(bool shell) => Size switch
    {
        "Compact" => shell ? 54 : 44,
        "Large" => shell ? 76 : 64,
        _ => shell ? 64 : 52
    };
    internal int Reserved(bool shell) => AutoHide ? Grip : Height(shell);

    internal WorkspaceBounds Work(WorkspaceBounds display, int header, int strip)
    {
        if (!display.Valid || strip < 1 || header < 0 || (long)header + strip >= display.Height)
            throw new InvalidOperationException("The display is too small for this taskbar.");
        return display with { Top = display.Top + header + (Top ? strip : 0), Height = display.Height - header - strip };
    }

    internal static WorkspaceBounds Expand(WorkspaceBounds strip, int height, bool top) =>
        strip with { Top = top ? strip.Top : strip.Bottom - height, Height = height };
}

// All rectangles use the same physical screen pixels. Recompute from the
// reservation each time, never from the previously displaced window.
internal static class TaskbarClearance
{
    internal const int RevealEdge = 2;

    internal static WorkspaceBounds JoinTop(WorkspaceBounds side, WorkspaceBounds work,
        WorkspaceBounds top, bool right)
    {
        if (!side.Valid || !work.Valid || !top.Valid ||
            side.Top < top.Top || side.Top > top.Bottom || work.Top != top.Bottom ||
            (right ? side.Left != work.Right || top.Right != side.Left
                   : side.Right != work.Left || top.Left != side.Right)) return side;
        return side with { Top = top.Top, Height = side.Bottom - top.Top };
    }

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
