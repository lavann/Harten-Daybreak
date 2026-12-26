using System;

namespace Daybreak;

internal static class TaskbarClearanceChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        var monitor = new WorkspaceBounds(0, 0, 1920, 1080);
        var bar = new WorkspaceBounds(0, 1015, 1852, 65);
        var hidden = new WorkspaceBounds(0, 1078, 1920, 40);
        var shown = hidden with { Top = 1040 };
        var resting = bar with { Height = 63 };
        var lifted = bar with { Top = 975 };
        var side = new WorkspaceBounds(1852, 0, 68, 1015);
        var work = new WorkspaceBounds(0, 0, 1852, 1015);
        expect(TaskbarClearance.Join(side, work, bar, resting, true) == side with { Height = 1078 },
            "fixed right sidebar fills the 68 by 63 corner without blocking the reveal strip");
        expect(TaskbarClearance.Join(side, work, bar, lifted, true) == side with { Height = 1040 },
            "right sidebar ends at the native taskbar top when Windows reveals");
        expect(TaskbarClearance.Join(side, work, bar, bar, true).Bottom == bar.Bottom,
            "side and bottom edges align without auto-hide");
        expect(TaskbarClearance.Join(side, work, bar with { Width = 1800 }, resting, true) == side &&
            TaskbarClearance.Join(side, work, bar, lifted with { Left = 40 }, true) == side &&
            TaskbarClearance.Join(side, work, bar, default, true) == side &&
            TaskbarClearance.Join(side, work with { Height = 960 }, bar, resting, true) == side,
            "a missing, unrelated or stale taskbar never extends the sidebar");
        WorkspaceBounds Resolve(WorkspaceBounds? native) => TaskbarClearance.Resolve(bar, monitor, native, true);

        expect(Resolve(null) == resting && Resolve(hidden) == resting,
            "auto-hide preserves the native two-pixel reveal edge");
        expect(Resolve(shown) == lifted && lifted.Bottom == shown.Top,
            "a 40-pixel native taskbar no longer covers 38 pixels of Daybreak at 125% DPI");
        expect(Resolve(shown) == lifted && Resolve(hidden) == resting && Resolve(shown) == lifted,
            "repeated reveals do not accumulate offsets");
        expect(TaskbarClearance.Resolve(bar, monitor, shown, false) == bar,
            "a fixed Windows taskbar relies on normal reservation negotiation");
        expect(Resolve(new(1920, 1040, 1200, 40)) == resting && Resolve(new(0, 10, 1920, 40)) == resting &&
            Resolve(new(0, 1040, 0, 40)) == resting && Resolve(monitor) == resting,
            "ignore unrelated screens, non-bottom and invalid taskbar rectangles");
        expect(TaskbarClearance.Resolve(new(0, 960, 1852, 65), monitor, shown, true) == new WorkspaceBounds(0, 960, 1852, 65),
            "an intervening appbar already providing clearance needs no extra offset");
        bool clear = true;
        foreach (int height in new[] { 52, 65, 78, 104 })
        {
            var screen = new WorkspaceBounds(-2560, -900, 2560, 1440);
            var reserved = new WorkspaceBounds(-2480, screen.Bottom - height, 2480, height);
            for (int reveal = 0; reveal <= 96; reveal++)
            {
                var drawer = new WorkspaceBounds(screen.Left, screen.Bottom - reveal, screen.Width, 96);
                var result = TaskbarClearance.Resolve(reserved, screen, drawer, true);
                var left = new WorkspaceBounds(screen.Left, screen.Top, 80, screen.Height - height);
                var desktop = new WorkspaceBounds(reserved.Left, screen.Top, reserved.Width, left.Height);
                var joined = TaskbarClearance.Join(left, desktop, reserved, result, false);
                clear &= joined.Top == screen.Top && joined.Right == result.Left && joined.Bottom == result.Bottom;
                clear &= result.Left == reserved.Left && result.Right == reserved.Right &&
                    result.Bottom == screen.Bottom - Math.Max(2, reveal) &&
                    (reveal <= 2 ? result.Top == reserved.Top : result.Height == reserved.Height);
            }
        }
        expect(clear, "preserve the joined left corner, width, clearance and full height across animation, negative origins and DPI");
    }
}
