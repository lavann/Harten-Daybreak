using System;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class SwitchListChecks
{
    private static LiveWindow Window(int handle, string appKey, string app, string title)
    {
        var area = new WorkspaceBounds(0, 0, 1600, 900);
        var info = new WorkspaceWindow(appKey, app, $"session-{handle}", $"caption-{handle}",
            "Sample screen", area, area, "Normal");
        uint pid = Environment.ProcessId == 200 ? 201u : 200u;
        return new LiveWindow(handle, pid, title, info, @"C:\Example\ImageOnly.exe", "ModelOnly!App");
    }

    internal static void Run(Action<bool, string> expect)
    {
        var single = new SwitchGroup("editor","Editor",[Window(21, "editor", "Editor","Draft")], false);
        var row = single.Windows[0];
        var fresh = single with { Windows = [row with { Info = row.Info with { } }] };
        expect(SwitchList.Same([single],[fresh]), "a new inventory containing the same values skips a repaint");
        foreach (var different in new[]
        {
            single with { Active = true }, single with { WindowNumbers = [2] },
            single with { Windows = [row with { Title = "New title" }] },
            single with { Windows = [row with { ProcessStarted = 42 }] },
            single with { Windows = [row with { Info = row.Info with { Device = "Other" } }] },
            single with { Windows = [row with { Info = row.Info with { State = "Minimized" } }] }
        }) expect(!SwitchList.Same([single],[different]), "changes in presentation or identity are never deduplicated");
        expect(WindowSignals.Relevant(WindowSignals.Destroy,true,false,false,false) &&
            !WindowSignals.Relevant(WindowSignals.Destroy,false,false,false,false),
            "only tracked closures invalidate the stable inventory");
        expect(WindowSignals.Relevant(WindowSignals.Show,false,true,false,false) &&
            !WindowSignals.Relevant(WindowSignals.Show,false,false,false,false),
            "new visible top-level windows request discovery");
        expect(WindowSignals.Relevant(WindowSignals.Name,true,true,false,false) &&
            !WindowSignals.Relevant(WindowSignals.Name,true,true,true,false),
            "title changes are ignored for numbered windows");
        expect(!WindowSignals.Relevant(WindowSignals.Location,true,true,false,true) &&
            WindowSignals.Relevant(WindowSignals.MoveEnd,true,true,false,false),
            "moving a window defers position refresh to the end of the drag");
        expect(WindowSignals.Relevant(WindowSignals.Foreground,false,false,true,false) &&
            WindowSignals.Relevant(WindowSignals.Desktop,false,false,true,false) &&
            WindowSignals.Relevant(WindowSignals.Cloak,true,false,true,false) &&
            WindowSignals.Relevant(WindowSignals.Uncloak,false,true,true,false),
            "focus and desktop changes still work with private labels");
        expect(single.ShouldMinimise(21), "live taskbar target overrides stale inactive polling state");
        expect(!(single with { Active = true }).ShouldMinimise(22), "inactive taskbar window comes forward");
        expect(!single.ShouldMinimise(0), "ordinary switch, preview and jump requests cannot minimise");
        var groupButton = single with { Windows = [single.Windows[0], Window(22,"editor","Editor","Other")] };
        expect(!groupButton.ShouldMinimise(21), "grouped taskbar icon still selects between windows");

        expect(SwitchList.MoveSelection(0, -1, 1) == -1 && SwitchList.MoveSelection(0, 0, -1) == -1,
            "empty switcher has no selection");
        expect(SwitchList.MoveSelection(5, -1, 1) == 0 && SwitchList.MoveSelection(5, -1, -1) == 4 &&
            SwitchList.MoveSelection(5, -1, 8) == 0 && SwitchList.MoveSelection(5, -1, -8) == 4,
            "arrows and pages enter an unselected list at the appropriate end");
        expect(SwitchList.MoveSelection(1, -1, -1) == 0 && SwitchList.MoveSelection(1, 0, 1) == 0 &&
            SwitchList.MoveSelection(1, 0, -1) == 0, "a single row stays selected in either direction");
        expect(SwitchList.MoveSelection(5, 0, -1) == 0 && SwitchList.MoveSelection(5, 4, 1) == 4 &&
            SwitchList.MoveSelection(5, 0, 1) == 1 && SwitchList.MoveSelection(5, 4, -1) == 3,
            "arrow navigation stops at the first and last windows without wrapping");
        expect(SwitchList.MoveSelection(12, 2, 5) == 7 && SwitchList.MoveSelection(12, 7, -5) == 2 &&
            SwitchList.MoveSelection(12, 7, int.MaxValue) == 11 && SwitchList.MoveSelection(12, 2, int.MinValue) == 0,
            "page steps clamp to the available rows without overflowing");
        expect(SwitchList.MoveSelection(3, -1, 0) == -1 && SwitchList.MoveSelection(3, 1, 0) == 1,
            "a zero step leaves selection unchanged");

        const int denied = 5;
        var taskManager = Path.Combine(Environment.SystemDirectory, "Taskmgr.exe");
        var systemCommand = WorkspaceWindows.RestoreCommand(taskManager.ToUpperInvariant(), denied);
        expect(systemCommand == taskManager, "denied Task Manager restore uses the canonical Windows command");
        expect(WorkspaceWindows.RestoreCommand(taskManager, 0) == null &&
               WorkspaceWindows.RestoreCommand(taskManager, 1400) == null,
            "other errors, including an invalid window handle, never request a launch");
        foreach (string? path in new[] { null, "", "Taskmgr.exe", @"C:\Example\Taskmgr.exe",
                     taskManager + ".old", Path.Combine(Environment.SystemDirectory, "notepad.exe") })
            expect(WorkspaceWindows.RestoreCommand(path, denied) == null,
                "never launch an arbitrary window image or a Task Manager lookalike");

        var a = Window(1, "profile-alpha", "Google Chrome", "Design guide");
        var editor = Window(2, "editor", "Text editor", "Release\t notes\r\n draft");
        var b = Window(3, "profile-bravo", "Google Chrome", "Issue list");
        var tab = Window(4, a.Info.AppKey, a.Info.App, "Build report");
        var minimised = tab with { Info = tab.Info with { State = "Minimized" } };
        var first = SwitchList.Build([a, editor, b, minimised], 4, false);
        expect(first.Select(g => g.Key).SequenceEqual(["profile-alpha", "editor", "profile-bravo"]),
            "first switch list follows capture order and separates Chrome profile keys");
        expect(first[0].Windows.Select(w => w.Handle).SequenceEqual(new nint[] { 1, 4 }) &&
               first[0].Windows[1].Info.State == "Minimized", "minimised windows remain in their app group");
        expect(first.Single(g => g.Active).Key == a.Info.AppKey, "foreground can be any member of the group");
        expect(first[0].Name != first[2].Name && first[0].Name.StartsWith("Google Chrome") &&
               first[2].Windows.Single().Info.App == first[2].Name, "same app labels are distinguishable in flat results");
        expect(first[1].Windows.Single().Title == "Release notes draft", "collapse multiline display titles");

        var extra = Window(5, "other", "Viewer", "Search results");
        var next = SwitchList.Build([extra, b, tab, editor, a with { Title = "Renamed" }], 3, false, first);
        expect(next.Select(g => g.Key).SequenceEqual(["profile-alpha", "editor", "profile-bravo", "other"]) &&
               next[0].Windows.Select(w => w.Handle).SequenceEqual(new nint[] { 1, 4 }),
            "foreground and z-order changes keep prior ranks and append new groups");
        expect(next[2].Active && next.Count(g => g.Active) == 1 && next[0].Windows[0].Title == "Renamed",
            "stable ordering still updates foreground and titles");
        var closed = SwitchList.Build([b, editor], 0, false, next);
        expect(closed.Count == 2 && !closed.Any(g => g.Active) && closed[1].Name == first[2].Name,
            "closing a profile preserves the surviving profile's visible number");
        var reopened = SwitchList.Build([a, b], 999, false, closed);
        expect(reopened[0].Name == first[2].Name && reopened[1].Name != reopened[0].Name &&
               !reopened.Any(g => g.Active), "reopening a profile leaves its sibling stable and never invents focus");
        var replacement = a with { Info = a.Info with { SessionKey = "replacement" } };
        var recycled = SwitchList.Build([replacement, tab], 1, false, first).Single();
        expect(recycled.Windows[^1].Info.SessionKey == "replacement", "handle reuse does not inherit an old rank");

        var invalid = SwitchList.Build([
            a with { Handle = 0 }, a with { Handle = -1 }, a with { ProcessId = 0 },
            a with { ProcessId = (uint)Environment.ProcessId }, a with { Info = a.Info with { AppKey = " " } },
            a with { Info = a.Info with { SessionKey = "" } }
        ], 1, false);
        expect(invalid.Count == 0, "invalid identities and own windows are excluded");
        var deduped = SwitchList.Build([a, b with { Handle = a.Handle }, a with { Handle = b.Handle }, b], 3, false);
        expect(deduped.Count == 2 && deduped.All(g => g.Windows.Count == 1) &&
               deduped.Single(g => g.Active).Key == b.Info.AppKey, "reject duplicate handles and sessions without consuming valid rows");
        var duplicate = tab with { Title = "design GUIDE" };
        var blank = Window(6, a.Info.AppKey, a.Info.App, " \t");
        var titles = SwitchList.Build([a, duplicate, blank], 0, false).Single().Windows;
        expect(titles.Select(w => w.Title).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 3 &&
               titles.All(w => w.Title.Length > 0) && titles[2].Title == "Window 3",
            "blank titles and case-insensitive duplicate titles get distinct labels");
        expect(SwitchList.Build([blank with { Info = blank.Info with { App = blank.ImagePath! } }], 0, false)
            .Single().Name == "Application", "never fall back to a native path as an app label");

        expect(SwitchList.Filter(first, null, "  REPORT\tChRoMe\nbuILd ").Single().Handle == tab.Handle,
            "search terms span display app and caption in any order");
        expect(SwitchList.Filter(first, b.Info.AppKey, "guide").Count == 0 &&
               SwitchList.Filter(first, b.Info.AppKey, "").Single().Handle == b.Handle,
            "app selection limits results to the requested profile");
        expect(SwitchList.Filter(closed, a.Info.AppKey, "").Count == 0 &&
               SwitchList.Filter(first, "", "").Count == 0, "stale and empty keys never widen to all apps");
        expect(SwitchList.Filter(first, null, "  ").Select(w => w.Handle).SequenceEqual(new nint[] { 1, 4, 2, 3 }),
            "empty query preserves grouped order");

        var hidden = SwitchList.Build([tab, a, b], 4, true, first);
        var privateRows = SwitchList.Filter(hidden, null, "");
        expect(privateRows.All(w => w.Info.CaptionKey == "" && w.Title.StartsWith("Window ") &&
                                w.ImagePath == a.ImagePath) && hidden[0].Name == first[0].Name,
            "private results preserve app identities and icon lookup but remove title information");
        foreach (var term in new[] { "guide", "report", "issue", "ImageOnly", "ModelOnly", "profile-alpha", "caption-", "session-" })
            expect(SwitchList.Filter(hidden, null, term).Count == 0, "private search excludes original titles and native metadata");
        expect(SwitchList.Filter(hidden, a.Info.AppKey, "Chrome Window 2").Single().Handle == 4,
            "private search uses visible names and ordinals");
        var survivor = SwitchList.Build([tab], 4, true, hidden).Single().Windows.Single();
        expect(survivor.Title == "Window 2", "closing the first window leaves the second private label stable");
        expect(SwitchList.Build([tab], 0, false, hidden).Single().Windows.Single().Title == "Build report" &&
               first[0].Windows[0].Info.CaptionKey == "caption-1" && a.Title == "Design guide",
            "privacy changes use fresh captures without mutating input or previous snapshots");
    }
}
