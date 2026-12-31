using System;

namespace Daybreak;

internal static class SnapLayoutChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        var left = new WorkspaceScreen("Side", new(-1600, 20, 1600, 900), false);
        var main = new WorkspaceScreen("Main", new(0, 20, 1920, 1040), true);
        var portrait = new WorkspaceScreen("Portrait", new(1920, -600, 1080, 1920), false);
        var above = new WorkspaceScreen("Above", new(-1367, -799, 1367, 767), false);
        WorkspaceScreen[] displays = [portrait, above, left, main];
        WorkspaceBounds area = above.Area;
        WorkspaceBounds Zone(SnapZone zone) => SnapLayout.Target(area, zone);
        expect(Zone(SnapZone.Fill) == area && Zone(SnapZone.Left) == new WorkspaceBounds(-1367, -799, 684, 767) &&
            Zone(SnapZone.Right) == new WorkspaceBounds(-683, -799, 683, 767),
            "odd halves use the work area including negative origins");
        expect(Zone(SnapZone.Top).Bottom == Zone(SnapZone.Bottom).Top &&
            Zone(SnapZone.Bottom).Bottom == area.Bottom && Zone(SnapZone.Top).Height == 384,
            "top and bottom use one rounded horizontal seam");
        expect(Zone(SnapZone.TopLeft) == new WorkspaceBounds(-1367, -799, 684, 384) &&
            Zone(SnapZone.TopRight) == new WorkspaceBounds(-683, -799, 683, 384) &&
            Zone(SnapZone.BottomLeft) == new WorkspaceBounds(-1367, -415, 684, 383) &&
            Zone(SnapZone.BottomRight) == new WorkspaceBounds(-683, -415, 683, 383),
            "all four corners preserve the same seams");
        expect(Zone(SnapZone.FirstThird).Width == 456 && Zone(SnapZone.MiddleThird).Width == 455 &&
            Zone(SnapZone.LastThird).Width == 456 && Zone(SnapZone.LeftTwoThirds).Right == Zone(SnapZone.LastThird).Left &&
            Zone(SnapZone.RightTwoThirds).Left == Zone(SnapZone.FirstThird).Right,
            "thirds and two-thirds share edges");
        expect(SnapLayout.Target(main.Area, SnapZone.Centre) == new WorkspaceBounds(240, 150, 1440, 780),
            "centre uses 75 percent of each usable dimension with equal margins");

        var window = new WorkspaceBounds(-1200, 245, 800, 450);
        var moved = SnapLayout.Move(window, left.Area, portrait.Area);
        expect(moved == new WorkspaceBounds(2190, -120, 540, 960) &&
            SnapLayout.Move(moved, portrait.Area, left.Area) == window,
            "a centred half-size window maps proportionally to a portrait display and back");
        expect(SnapLayout.Move(new(-2000, -400, 2300, 1500), left.Area, main.Area) == main.Area &&
            SnapLayout.Move(new(-1, 919, 1, 1), left.Area, new(20, 10, 5, 3)) == new WorkspaceBounds(24, 12, 1, 1),
            "oversized and single-pixel windows stay within the destination");
        var first = SnapLayout.Move(Zone(SnapZone.Left), area, portrait.Area);
        var second = SnapLayout.Move(Zone(SnapZone.Right), area, portrait.Area);
        expect(first.Left == portrait.Area.Left && first.Right == second.Left && second.Right == portrait.Area.Right,
            "adjacent snapped windows keep their common edge after a screen move");
        expect(SnapLayout.Fit(new(-3020, 2030, 400, 100), area) == new WorkspaceBounds(area.Left, area.Bottom - 100, 400, 100) &&
            SnapLayout.Fit(main.Area, area) == area && SnapLayout.Fit(window, left.Area) == window,
            "fit moves overhanging rectangles and shrinks only oversized dimensions");

        expect(SnapLayout.Current(new(-300, 20, 450, 400), displays) == left &&
            SnapLayout.Current(new(1800, 20, 650, 400), displays) == portrait &&
            SnapLayout.Current(area, displays) == above, "choose the display with greatest area of intersection");
        expect(SnapLayout.Current(new(-100, 20, 200, 400), displays) == main &&
            SnapLayout.Current(window, [portrait, main]) == main && SnapLayout.Current(window, [portrait, above]) == portrait,
            "ties and unplugged displays fall back to primary then first usable screen");
        expect(SnapLayout.Current(window, [main with { Area = default }, portrait]) == portrait,
            "ignore a disappearing monitor with no work area");

        SnapZone? Edge(int x, int y) => SnapLayout.Edge(area, x, y, 8);
        int l = area.Left, t = area.Top, r = area.Right - 1, b = area.Bottom - 1;
        SnapZone? Plain(int x, int y) => SnapLayout.Edge(area, x, y, 8, sidesOnly:true);
        expect(Plain(l, t) == SnapZone.Left && Plain(r, b) == SnapZone.Right &&
            Plain(l + 7, t + 40) == SnapZone.Left && Plain(r - 7, b - 40) == SnapZone.Right,
            "plain edge dragging uses halves, including the last pixel of a side");
        expect(Plain(l + 8, t) == null && Plain(r - 8, b) == null && Plain(l - 1, t) == null &&
            Plain(r + 1, b) == null && Plain(l, b + 1) == null, "no plain top, bottom or adjacent monitor snap");
        expect(Edge(l, t) == SnapZone.TopLeft && Edge(r, t) == SnapZone.TopRight &&
            Edge(l, b) == SnapZone.BottomLeft && Edge(r, b) == SnapZone.BottomRight,
            "corners take priority over adjacent edge gestures");
        expect(Edge(l + 7, t + 8) == SnapZone.Left && Edge(r - 7, b - 8) == SnapZone.Right &&
            Edge(l + 8, t + 7) == SnapZone.Fill && Edge(r - 8, b - 7) == SnapZone.Bottom,
            "edge threshold counts in-bounds pixels and the top edge fills the work area");
        expect(Edge(l + 8, t + 8) == null && Edge(r + 1, t) == null && Edge(l - 1, b) == null &&
            Edge(l, b + 1) == null && Edge(r, t - 1) == null,
            "do not snap from the interior, taskbar or adjacent monitor");
        expect(SnapLayout.Edge(new(-2, -3, 2, 2), -1, -2, 10) == SnapZone.BottomRight,
            "choose nearest edges when the threshold covers a small display");

        var extreme = new WorkspaceBounds(int.MinValue, int.MinValue, int.MaxValue, int.MaxValue);
        var opposite = new WorkspaceBounds(0, 0, int.MaxValue, int.MaxValue);
        expect(SnapLayout.Current(extreme, [main, above with { Area = extreme }]).Area == extreme &&
            SnapLayout.Move(extreme, extreme, opposite) == opposite &&
            SnapLayout.Fit(new(int.MinValue, int.MinValue, 2, 2), opposite) == new WorkspaceBounds(0, 0, 2, 2),
            "large physical coordinate deltas, proportions and areas use wide arithmetic");

        bool inside = true, seams = true;
        var zones = Enum.GetValues<SnapZone>();
        for (int size = 1; size <= 2048; size++)
        {
            var screen = new WorkspaceBounds(-size, -7, size, 2049 - size);
            foreach (var zone in zones)
            {
                var target = SnapLayout.Target(screen, zone);
                inside &= target.Width >= 1 && target.Height >= 1 && target.Left >= screen.Left &&
                    target.Top >= screen.Top && target.Right <= screen.Right && target.Bottom <= screen.Bottom;
            }
            if (size >= 3)
                seams &= SnapLayout.Target(screen, SnapZone.FirstThird).Right == SnapLayout.Target(screen, SnapZone.MiddleThird).Left &&
                    SnapLayout.Target(screen, SnapZone.MiddleThird).Right == SnapLayout.Target(screen, SnapZone.LastThird).Left;
        }
        expect(inside && seams, "all zones stay usable from one pixel through wide and tall areas");
        var invalid = new WorkspaceBounds(int.MaxValue - 1, 0, 2, 10);
        expect(Rejects<ArgumentOutOfRangeException>(() => SnapLayout.Target(default, SnapZone.Fill)) &&
            Rejects<ArgumentOutOfRangeException>(() => SnapLayout.Target(area, (SnapZone)999)) &&
            Rejects<ArgumentOutOfRangeException>(() => SnapLayout.Fit(window, invalid)) &&
            Rejects<ArgumentOutOfRangeException>(() => SnapLayout.Move(window, default, area)) &&
            Rejects<ArgumentOutOfRangeException>(() => SnapLayout.Move(window, area, invalid)) &&
            Rejects<ArgumentOutOfRangeException>(() => SnapLayout.Edge(area, 0, 0, 0)) &&
            Rejects<ArgumentOutOfRangeException>(() => SnapLayout.Current(default, displays)) &&
            Rejects<InvalidOperationException>(() => SnapLayout.Current(window, [])) &&
            Rejects<InvalidOperationException>(() => SnapLayout.Current(window, [left with { Area = invalid }])),
            "reject empty rectangles, overflow, unknown zones, invalid thresholds and unavailable screens");
    }

    private static bool Rejects<T>(Action test) where T : Exception
    {
        try { test(); }
        catch (T) { return true; }
        return false;
    }
}
