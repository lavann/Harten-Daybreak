using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Evidence = Daybreak.ProcessActions.Evidence;

namespace Daybreak;

// Use only synthetic evidence and inert handles. Never call the native Run entry point.
internal static class ProcessActionsChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        int pid = Environment.ProcessId == 501 ? 502 : 501;
        var row = new ProcessLine("Example.exe", pid, 0, 4096, 3, 123456);
        var original = new Evidence(pid, 123456, @"C:\Example\Example.exe", 42, 16,
            SameUser: true, SameSession: true, Interactive: true, Elevated: false, Critical: false, Protected: false);

        expect(ProcessActions.Candidate(row) && ProcessActions.Candidate(row with { Nested = true }),
            "a single process or a specific child row can be checked");
        foreach (var invalid in new[] { null, row with { Count = 2 }, row with { Id = 4 }, row with { Id = null },
            row with { Id = Environment.ProcessId }, row with { Started = null }, row with { Started = 0 },
            row with { Name = "" }, row with { Name = "Example" }, row with { Name = @"C:\Example.exe" } })
            expect(!ProcessActions.Candidate(invalid), "exclude groups, uncertain identities and the current process");
        foreach (string name in new[] { "Harten.Daybreak.exe", "Daybreak.exe", "Taskmgr.exe", "ExPlOrEr.ExE",
            "ShellExperienceHost.exe", "dwm.exe", "svchost.exe", "services.exe", "winlogon.exe" })
            expect(!ProcessActions.Candidate(row with { Name = name }), "exclude Daybreak and Windows components");

        var steps = new List<string>();
        ProcessActionResult Simulate(Evidence? before, Evidence? after, bool end = true, bool confirm = true, bool sent = true)
        {
            steps.Clear();
            int opened = 0;
            return ProcessActions.RunCore(row, end, () => { steps.Add("confirm"); return confirm; },
                (requested, terminate) =>
                {
                    if (requested != pid) throw new Exception("Wrong synthetic target");
                    steps.Add(terminate ? "open-end" : "open-query");
                    return new FakeTarget(++opened, opened == 1 ? before : after, steps, sent);
                });
        }

        foreach (var unsafeTarget in new Evidence?[] { null, original with { Started = 987654 }, original with { Pid = pid + 1 },
            original with { Image = @"C:\Example\Another.exe" }, original with { SameUser = false },
            original with { SameSession = false }, original with { Interactive = false }, original with { Elevated = true },
            original with { Critical = true }, original with { Protected = true },
            original with { Window = 0 }, original with { Thread = 0 } })
        {
            expect(!Simulate(unsafeTarget, original).Success && steps.SequenceEqual(["open-query", "check-1", "dispose-1"]),
                "a failed preflight cannot request confirmation or termination rights");
            expect(!Simulate(original, unsafeTarget).Success && steps.SequenceEqual(
                ["open-query", "check-1", "confirm", "open-end", "check-2", "dispose-2", "dispose-1"]),
                "repeat safety checks on the final handle and reject changes");
        }
        foreach (var changed in new[] { original with { Window = 44 }, original with { Thread = 17 },
            original with { Image = @"C:\Moved\Example.exe" } })
            expect(!Simulate(original, changed, end: false).Success && !steps.Contains("close-2"),
                "a different window, thread or path invalidates confirmation");

        foreach (bool end in new[] { false, true })
        {
            var cancelled = Simulate(original, original, end, confirm: false);
            expect(!cancelled.Success && cancelled.Message.Contains("cancelled") &&
                steps.SequenceEqual(["open-query", "check-1", "confirm", "dispose-1"]), "cancelling cannot issue a request");
            var denied = Simulate(original, original, end, sent: false);
            expect(!denied.Success && denied.Message != cancelled.Message && !denied.Message.Contains("cancelled"),
                "denial is distinct from cancellation");
            expect(Simulate(original, original, end).Success && steps.SequenceEqual(
                ["open-query", "check-1", "confirm", end ? "open-end" : "open-query", "check-2",
                    end ? "end-2" : "close-2", "dispose-2", "dispose-1"]),
                "issue one request on the freshly verified handle and dispose both handles");
        }
        var missing = ProcessActions.RunCore(row, false, () => throw new Exception("Unexpected confirmation"),
            (_, _) => throw new IOException());
        expect(!missing.Success && missing.Message.Length > 0, "a vanished process produces an actionable failure");
    }

    private sealed class FakeTarget(int number, Evidence? sample, List<string> steps, bool sent) : ProcessActions.ITarget
    {
        public Evidence? Inspect() { steps.Add($"check-{number}"); return sample; }
        public bool Request(Evidence verified, bool endTask)
        {
            if (!ReferenceEquals(verified, sample)) throw new Exception("Wrong evidence");
            steps.Add((endTask ? "end-" : "close-") + number);
            return sent;
        }
        public void Dispose() => steps.Add($"dispose-{number}");
    }
}
