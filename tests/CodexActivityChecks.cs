using System;
using System.Linq;

namespace Daybreak;

internal static class CodexActivityChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        var at = new DateTimeOffset(2030, 4, 10, 9, 0, 0, TimeSpan.Zero);
        var main = new ProcessRow(12, "Codex.exe", 12.5, 1048576, 16, 500);
        var helper = new ProcessRow(14, "CODEX Helper (Renderer).EXE", 3.25, 2097152, 8, 501);
        var cli = new ProcessRow(30, "codex", 4.25, 1024, 5, 502);
        ProcessSnapshot Sample(params ProcessRow[] rows) => new(rows, 83, 91, at);
        var processes = Sample(main, helper, cli, main, main with { Id = 0 });
        var app = CodexActivity.Build(processes, null, false);
        expect(app.Processes.SequenceEqual([main, helper, cli]) && app.Cpu == 20 && app.WorkingSet == 3146752,
            "Codex processes count each positive PID once and sum bytes independently of machine totals");
        expect(!app.HasPulse && app.Total == 0 && !app.PrivateDisplay, "standalone Codex view needs no Pulse data");
        foreach (var name in new[] { "ChatGPT.exe", "OpenAI.Codex.exe", "codex-backup.exe", "codex.exe.exe",
                     "Codex Helper (Other)", @"C:\Example\codex.exe", "node.exe", "pwsh", "chrome.exe" })
        {
            var other = CodexActivity.Build(Sample(main with { Name = name }), null, false);
            expect(other is { Processes.Count: 0, Cpu: null, WorkingSet: null },
                "Codex excludes unrelated names, paths and generic helpers");
        }
        expect(CodexActivity.Build(Sample(main with { Name = "codex-command-runner.exe" },
            helper with { Name = "codex-windows-sandbox-setup.exe" }), null, false).Processes.Count == 2,
            "Codex includes known Windows helpers");
        expect(CodexActivity.Build(Sample(main, helper with { Cpu = null }), null, false)
            is { Cpu: null, WorkingSet: 3145728 }, "missing CPU keeps working set");
        expect(CodexActivity.Build(Sample(main, helper with { WorkingSet = null }), null, false)
            is { Cpu: 15.75, WorkingSet: null }, "missing working set keeps CPU");
        expect(CodexActivity.Build(Sample(main with { WorkingSet = long.MaxValue }, helper with { Cpu = double.NaN }),
            null, false) is { Cpu: null, WorkingSet: null }, "invalid metrics do not overflow or become zero");

        AgentEntry Agent(int n, string status) => new($"aaaaaaaa-0000-4000-8000-{n:D12}",
            "Fictional private name", status, "Fictional private report", at);
        var active = Agent(1, "Active");
        var pulse = new PulseSnapshot([
            active with { Id = active.Id.ToUpperInvariant(), Status = "Waiting", Updated = at.AddSeconds(-2) },
            active, Agent(2, "Waiting"), Agent(3, "Idle"), Agent(4, "Stale") with { PendingInput = true },
            Agent(5, "Error"), Agent(6, "Unknown"), Agent(7, "Other"),
            active with { Id = "local:" + active.Id }, active with { Id = "other:agent" },
            active with { Id = Guid.Empty.ToString("D") }, active with { Id = "invalid" }
        ], at, null) { Scope = "Fictional private workspace" };
        var combined = CodexActivity.Build(processes, pulse, false);
        expect(combined is { HasPulse: true, Active: 1, Waiting: 1, Idle: 1, Stale: 1, Errors: 1, Unknown: 2, Total: 7 },
            "Codex counts unique local conversations by latest status and excludes other providers");
        expect(combined.Cpu == app.Cpu && combined.WorkingSet == app.WorkingSet,
            "conversation counts cannot change process resources");
        var hidden = CodexActivity.Build(processes, pulse, true);
        expect(hidden.PrivateDisplay && hidden.Total == combined.Total && hidden.Active == combined.Active &&
               hidden.Waiting == combined.Waiting && !hidden.ToString().Contains("Fictional") &&
               !hidden.ToString().Contains(active.Id), "private Codex activity exposes counts without retaining conversation details");
        expect(CodexActivity.Build(Sample(), pulse, false) is { Total: 7, Processes.Count: 0, Cpu: null },
            "selected Codex threads can exist with no running Codex processes");
        expect(!CodexActivity.Build(processes, new([], DateTimeOffset.MinValue, null), false).HasPulse &&
               !CodexActivity.Build(processes, new([], at, "Source unavailable"), true).HasPulse,
            "initial and unavailable Pulse samples have no confirmed activity");
    }
}
