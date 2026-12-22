using System;
using System.Linq;

namespace Daybreak;

internal static class WorkspaceLayoutChecks
{
    private static readonly WorkspaceBounds Area = new(-1600, 100, 1600, 900);

    private static WorkspaceWindow Window(string session = "", string caption = "", string app = "editor") =>
        new(app, "Example", session, caption, "Side", Area, new(-1360, 180, 800, 450), "Normal");

    internal static void Run(Action<bool, string> expect)
    {
        var window = Window();
        var primary = new WorkspaceScreen("Main", new(0, 24, 1920, 1080), true);
        var side = new WorkspaceScreen("SIDE", Area, false);
        var smaller = side with { Area = new(120, 40, 1200, 720) };
        expect(WorkspaceLayout.Map(window, [primary, side]) == window.Bounds,
            "workspace keeps exact negative-origin coordinates on the same monitor");
        foreach (string state in new[] { "Normal", "Minimized", "Maximized" })
            expect(WorkspaceLayout.Map(window with { State = state }, [primary, smaller]) == new WorkspaceBounds(300, 104, 600, 360),
                $"workspace scales {state} restore rectangle with work area and moved origin");
        expect(WorkspaceLayout.Map(window, [side with { Device = "Other" }, primary]) == new WorkspaceBounds(288, 120, 960, 540),
            "missing display falls back to primary rather than enumeration order");
        expect(WorkspaceLayout.Map(window, [side with { Device = "Other" }]) == window.Bounds,
            "first usable display if no primary reported");
        expect(WorkspaceLayout.Map(window, [side with { Area = default }, primary]) == new WorkspaceBounds(288, 120, 960, 540),
            "ignore zero-size display");
        bool rejected = false;
        try { WorkspaceLayout.Map(window, []); }
        catch (InvalidOperationException) { rejected = true; }
        expect(rejected, "no display means no invented restore position");

        var oversized = window with { Bounds = new(-2400, -200, 2600, 1800) };
        expect(WorkspaceLayout.Map(oversized, [smaller]) == smaller.Area, "oversized window fits available work area");
        var outside = window with { Bounds = new(int.MinValue, int.MaxValue, 600, 320) };
        expect(WorkspaceLayout.Map(outside, [side]) == new WorkspaceBounds(-1600, 680, 600, 320),
            "extreme positions clamp without integer overflow or losing size");
        var odd = side with { Area = new(-1365, -200, 1365, 767) };
        var left = WorkspaceLayout.Map(window with { Bounds = new(-1600, 100, 800, 900) }, [odd]);
        var right = WorkspaceLayout.Map(window with { Bounds = new(-800, 100, 800, 900) }, [odd]);
        expect(left.Left == odd.Area.Left && left.Right == right.Left && right.Right == odd.Area.Right,
            "adjacent windows keep a shared edge at odd resolutions");
        var lastPixel = WorkspaceLayout.Map(window with { Bounds = new(-1, 999, 1, 1) },
            [side with { Area = new(50, 20, 100, 80) }]);
        expect(lastPixel == new WorkspaceBounds(149, 99, 1, 1), "rounding never loses a tiny window off the far edge");

        void Match(WorkspaceWindow[] saved, WorkspaceWindow[] current, int[] expected, string label)
        {
            var indices = WorkspaceLayout.Match(saved, current);
            expect(indices.SequenceEqual(expected) && indices.Where(i => i >= 0).Distinct().Count() == indices.Count(i => i >= 0),
                "workspace matches " + label);
        }
        var a = Window("session-a", "caption-a");
        var b = Window("session-b", "caption-b");
        var clone = Window("session-c", "caption-a");
        Match([], [a], [], "empty selection");
        Match([a, b], [], [-1, -1], "no live windows");
        Match([a], [a with { AppKey = "browser" }], [-1], "never cross apps even with matching session and title");
        Match([a with { AppKey = "" }], [a with { AppKey = "" }], [-1], "empty app keys cannot establish identity");
        Match([a], [Window("new", "changed")], [0], "unique single-window app after restart and title change");
        Match([a, b], [b, a], [1, 0], "live identities independent of z-order");
        Match([a, b], [a with { CaptionKey = b.CaptionKey }, b with { CaptionKey = a.CaptionKey }], [0, 1],
            "live identity wins over swapped captions");
        Match([a, b], [Window("new-b", b.CaptionKey), Window("new-a", a.CaptionKey)], [1, 0],
            "unique captions after restart");
        Match([a, b], [a, Window("third", "unrelated")], [0, -1], "do not claim an unrelated leftover window");
        Match([a, clone], [Window("new", a.CaptionKey)], [-1, -1], "duplicate saved captions remain ambiguous");
        Match([a], [clone, Window("new", a.CaptionKey)], [-1], "duplicate live captions remain ambiguous");
        Match([a, clone], [clone, Window("new", a.CaptionKey)], [1, 0], "session resolves one of two identical captions");
        Match([Window(), Window()], [Window(), Window()], [-1, -1], "no guessing by position or blank keys");
        Match([Window("same"), Window("same")], [Window("same")], [-1, -1], "duplicate session identities neither compete nor reuse");
        Match([a, b, Window(app: "music")], [Window(app: "music"), b], [-1, 1, 0], "independent applications and missing windows");
    }
}
