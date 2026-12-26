using System;
using System.Linq;

namespace Daybreak;

internal static class AltTabChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        expect(new Profile() is { WindowsKeyStart: false, AltTabSwitcher: false, TaskbarPreviews: true, TaskbarJumpLists: true },
            "upgrades preserve native shortcuts until enabled");
        var bounds = new WorkspaceBounds(0, 0, 1000, 720);
        LiveWindow Sample(int id) => new(id, 1234, $"Document {id}",
            new("app", "Sample", $"session{id}", "private", "main", bounds, bounds, "Normal"));
        SwitchGroup[] apps = [new("app", "Example", [Sample(1), Sample(2), Sample(3)], true) { WindowNumbers = [4,5,6] }];
        CycleTarget[] tools = [new(4, "Daybreak", "Project notes", null)];
        var set = AltTabOrder.Build(apps, tools, [7, 4, 2, 2, 1], 1, false);
        expect(set.Select(t => t.Handle).SequenceEqual(new nint[] {1,4,2}) &&
            set[2].External == apps[0].Windows[1], "Alt+Tab respects foreground and window order, not app grouping");
        expect(AltTabOrder.Next(3, 0, false) == 1 && AltTabOrder.Next(3, 2, false) == 0 &&
            AltTabOrder.Next(3, 0, true) == 2 && AltTabOrder.Next(3, 2, true) == 1,
            "cycle forward and back with wraparound");
        expect(AltTabOrder.Next(0, 0, false) == -1 && AltTabOrder.Next(1, 0, true) == 0 &&
            AltTabOrder.Next(3, -1, false) == 0 && AltTabOrder.Next(3, -1, true) == 2,
            "empty, single and unlisted foreground cases");
        var hidden = AltTabOrder.Build(apps, tools, [4, 2, 1], 1, true);
        expect(hidden[0].Title == "Window 4" && hidden[1].Title == "Window 1" &&
            hidden[2].External is { Title: "Window 5", Info.CaptionKey: "" } && apps[0].Windows[1].Title == "Document 2",
            "numbered Alt+Tab cards keep no captured title and do not change source records");
    }
}
