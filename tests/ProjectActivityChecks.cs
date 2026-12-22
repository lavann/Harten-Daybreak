using System;
using System.Linq;

namespace Daybreak;

// Synthetic snapshots only. No OS enumeration, app launches or user settings.
internal static class ProjectActivityChecks
{
    private const string Thread = "aaaaaaaa-0000-4000-8000-000000000001";
    private static readonly DateTimeOffset Now = new(2030, 5, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly WorkspaceBounds Bounds = new(0, 0, 1280, 720);

    private static Workspace Project(params WorkspaceWindow[] windows) =>
        new("bbbbbbbb-0000-4000-8000-000000000002", "Example", Now, windows);

    private static WorkspaceWindow Window(string key, string session, string app = "Editor") =>
        new(key, app, session, "", "Main", Bounds, Bounds, "Normal");

    private static LiveWindow Live(int hwnd, uint pid, WorkspaceWindow window, long started = 100) =>
        new(hwnd, pid, "Private caption", window) { ProcessStarted = started };

    internal static void Run(Action<bool, string> expect)
    {
        CheckAgents(expect);
        var first = Window("editor", "a");
        var other = Window("editor", "b");
        var viewer = Window("viewer", "c", "Viewer");
        var layout = Project(first, viewer, other);
        var editor = Live(1, 101, first);
        var second = Live(2, 101, other with { State = "Minimized" });
        var view = Live(3, 102, viewer);
        var a = new ProcessRow(101, "Editor.exe", 7.5, 4096, 3, 100);
        var b = new ProcessRow(102, "Viewer.exe", 2.5, 8192, 1, 100);
        var unrelated = a with { Id = 103, Cpu = 25, WorkingSet = 65536 };
        var apps = ProjectActivity.Applications(layout, [view, second, editor], [unrelated, b, a]);
        expect(apps is [{ AppKey: "editor", Open: 2, Saved: 2, Cpu: 7.5, WorkingSet: 4096, Shared: false, Uncertain: false },
            { AppKey: "viewer", Open: 1, Saved: 1, Cpu: 2.5, WorkingSet: 8192 }],
            "saved order, minimized windows, one count per owner and no unrelated namesake");
        expect(ProjectActivity.Applications(Project(), [editor], [a]).Count == 0,
            "projects without saved windows cannot attribute app usage");
        expect(ProjectActivity.Applications(layout, [], [a, b]).All(row =>
            row.Open == 0 && row.Cpu == null && row.WorkingSet == null && !row.Uncertain),
            "no running match means missing measurements, even with a live namesake process");
        expect(ProjectActivity.Applications(Project(first), [editor, second], [a]) is
            [{ Open: 1, Saved: 1, Shared: true, Cpu: 7.5, WorkingSet: 4096 }],
            "a verified host with another window is marked shared");
        expect(ProjectActivity.Applications(Project(first), [second, editor with { Info = Window("editor", "changed") }], [a])
            is [{ Open: 0, Uncertain: true, Cpu: null, WorkingSet: null }], "ambiguous candidates never borrow process costs");
        expect(ProjectActivity.Applications(Project(first), [editor with { Info = Window("editor", "reopened") }], [a])
            is [{ Open: 1, Uncertain: false, Cpu: 7.5 }], "a unique app match survives restart per WorkspaceLayout");
        expect(ProjectActivity.Applications(Project(first, other), [editor], [a]) is
            [{ Open: 1, Saved: 2, Cpu: 7.5 }], "measure verified windows when a sibling is closed");

        foreach (var processes in new ProcessRow[][] { [], [a with { Started = null }], [a with { Started = 101 }], [a, a] })
            expect(ProjectActivity.Applications(Project(first), [editor], processes) is
                [{ Open: 1, Uncertain: true, Cpu: null, WorkingSet: null }],
                "reject unavailable, unverified, recycled or duplicated PID samples");
        expect(ProjectActivity.Applications(Project(first), [editor with { ProcessStarted = null }], [a])
            is [{ Uncertain: true, Cpu: null, WorkingSet: null }], "window itself must carry a verified creation time");
        var independent = second with { ProcessId = 103 };
        expect(ProjectActivity.Applications(Project(first, other), [editor, independent], [a, unrelated]) is
            [{ Open: 2, Cpu: 32.5, WorkingSet: 69632 }], "sum distinct verified process owners");
        expect(ProjectActivity.Applications(Project(first, other), [editor, independent], [a, unrelated with { Cpu = null }])
            is [{ Cpu: null, WorkingSet: 69632 }], "CPU warmup preserves memory without an understated partial total");
        expect(ProjectActivity.Applications(Project(first), [editor], [a with { Cpu = 0, WorkingSet = null }])
            is [{ Cpu: 0, WorkingSet: null }], "a genuine zero is distinct from unavailable memory");

        var chromeA = Window("chromeA", "profile-a", "Google Chrome");
        var chromeB = Window("chromeB", "profile-b", "Google Chrome");
        var browser = a with { Name = "chrome.exe" };
        var shared = ProjectActivity.Applications(Project(chromeB, chromeA),
            [Live(1, 101, chromeA), Live(2, 101, chromeB)], [browser, browser with { Id = 900 }]);
        expect(shared is
            [{ Name: "Google Chrome · 1", AppKey: "chromeB", Open: 1, Shared: true, Cpu: 7.5, WorkingSet: 4096 },
             { Name: "Google Chrome · 2", AppKey: "chromeA", Open: 1, Shared: true, Cpu: null, WorkingSet: null }],
            "browser profiles have separate stable labels but one shared host cost");
        expect(ProjectActivity.Applications(Project(chromeB, chromeA), [Live(1, 101, chromeA)], [browser])
            is [{ Open: 0 }, { Name: "Google Chrome · 2", Open: 1, Shared: true, Cpu: 7.5 }],
            "a browser remains shared without a visible sibling and never inherits another profile's rank");
    }

    private static void CheckAgents(Action<bool, string> expect)
    {
        var project = Project(Window("editor", "a")) with
            { AgentIds = [Thread, "local:build", "local:Build", "local:review", "local:missing"] };
        var active = new AgentEntry(Thread, "Example", "Active", "Private summary", Now)
        {
            Questions = [new("a", Now, "Private question"), new("b", Now, "Second question")]
        };
        var waiting = new AgentEntry("local:build", "Build", "Waiting", "", Now);
        var stale = new AgentEntry("local:Build", "Older build", "Stale", "", Now) { PendingInput = true };
        var idle = new AgentEntry("local:review", "Review", "Idle", "", Now);
        var unrelated = new AgentEntry("local:other", "Not linked", "Active", "", Now);
        var all = new PulseSnapshot([unrelated, waiting, active, stale, idle], Now, null);
        var attention = new AttentionSnapshot([
            new(active, "Decision") { QuestionKey = "a" }, new(active, "Decision") { QuestionKey = "b" },
            new(idle, "Review"), new(unrelated, "Decision")
        ], Now, null, false, 0);
        var summary = ProjectActivity.Agents(project, all, attention, false);
        expect(summary is { Linked: 5, Active: 1, Waiting: 1, Idle: 1, Attention: 4, Unavailable: 2 },
            "linked-only status counts include stale and missing entries without duplicating pending work");
        expect(summary.Rows.SequenceEqual([waiting, active, stale, idle]) &&
            summary.AttentionIds.SetEquals([Thread, waiting.Id, stale.Id, idle.Id]),
            "rows retain Pulse order, distinct case-sensitive feed IDs and per-agent attention");
        var hidden = ProjectActivity.Agents(project, all, attention, true);
        expect(hidden is { Rows.Count: 0, AttentionIds.Count: 0, Attention: 4, Active: 1, Linked: 5 },
            "private mode retains counts but no row identifiers or text");
        var duplicate = active with { Id = Thread.ToUpperInvariant(), Status = "Idle", Updated = Now.AddMinutes(-5) };
        var unique = ProjectActivity.Agents([Thread, duplicate.Id], all with { Agents = [duplicate, active] },
            AttentionSnapshot.Empty, false);
        expect(unique is { Linked: 1, Active: 1, Attention: 1, Rows.Count: 1 } && unique.Rows[0] == active,
            "newest observation wins and pending questions count independently of inbox rendering");
        expect(ProjectActivity.Agents([idle.Id], all, AttentionSnapshot.Empty, false) is
            { Idle: 1, Attention: 0, AttentionIds.Count: 0 }, "reviewed items do not reappear as attention");
        expect(ProjectActivity.Agents(project, all with { Agents = [] }, attention, false) is
            { Unavailable: 5, Attention: 0, Rows.Count: 0 }, "an old inbox cannot reveal a deselected agent");
        expect(ProjectActivity.Agents(Array.Empty<string>(), all, attention, false) is
            { Linked: 0, Attention: 0, Rows.Count: 0 }, "unlinked projects do not fall back to every agent");
    }
}
