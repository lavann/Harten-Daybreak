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
        CheckBackground(row, original, expect);
    }

    private static void CheckBackground(ProcessLine visible, Evidence app, Action<bool, string> expect)
    {
        const uint normal = 0x20, lower = 0x4000;
        const BackgroundAction reduce = BackgroundAction.BelowNormal, restore = BackgroundAction.Normal,
            end = BackgroundAction.EndTask;
        var row = visible with { IsBackground = true, Priority = normal };
        var initial = app with { Windowless = true, Window = 0, Thread = 0, Priority = normal };
        var reduced = initial with { Priority = lower };
        var steps = new List<string>();
        ProcessActionResult Perform(BackgroundAction action, Evidence? before, Evidence? after,
            Evidence? final = null, bool consent = true, bool sent = true)
        {
            steps.Clear();
            var selection = action == restore ? row with { Priority = lower } : row;
            return ProcessActions.RunBackgroundCore(selection, action, () => { steps.Add("confirm"); return consent; },
                (pid, permission) =>
                {
                    if (pid != row.Id || (permission != null && permission != action))
                        throw new Exception("Incorrect process or rights");
                    steps.Add(permission?.ToString() ?? "query");
                    return new FakeBackground(permission, permission == null ? before : after, final, steps, sent);
                });
        }

        expect(!ProcessActions.Candidate(row) && !ProcessActions.BackgroundCandidate(visible) &&
            !ProcessActions.BackgroundCandidate(null), "never cross the desktop and background controls");
        expect(ProcessActions.BackgroundCandidate(row, reduce) && !ProcessActions.BackgroundCandidate(row, restore) &&
            ProcessActions.BackgroundCandidate(row with { Priority = lower }, restore) &&
            !ProcessActions.BackgroundCandidate(row with { Priority = lower }, reduce), "only switch between the two allowed priorities");
        foreach (uint? other in new uint?[] { null, 0, 0x40, 0x80, 0x100, 0x8000 })
            expect(!ProcessActions.BackgroundCandidate(row with { Priority = other }, reduce) &&
                !ProcessActions.BackgroundCandidate(row with { Priority = other }, restore),
                "leave unknown and unrelated priority classes alone");
        foreach (var invalid in new[] { row with { Count = 2 }, row with { Started = null }, row with { Id = null },
            row with { Id = Environment.ProcessId }, row with { Name = "Harten.Daybreak.exe" }, row with { Name = "explorer.exe" } })
            expect(!ProcessActions.BackgroundCandidate(invalid, end), "reject ambiguous background rows and shell processes");
        expect(!ProcessActions.BackgroundCandidate(row, (BackgroundAction)99), "unknown command has no privileges");

        foreach (var invalid in new Evidence?[] { null, app, initial with { Window = 77 }, initial with { Thread = 13 },
            initial with { Started = 765432 }, initial with { Pid = app.Pid + 1 }, initial with { SameUser = false },
            initial with { SameSession = false }, initial with { Interactive = false }, initial with { Elevated = true },
            initial with { Critical = true }, initial with { Protected = true } })
        {
            expect(!Perform(reduce, invalid, initial).Success && steps.SequenceEqual(["query", "inspect", "dispose"]),
                "a failed background check never reaches confirmation");
            expect(!Perform(end, initial, invalid).Success && !steps.Contains("terminate"),
                "never end a changed, protected or newly visible app");
        }
        expect(!Perform(reduce, reduced, reduced).Success && !steps.Contains("confirm"),
            "reject a priority that changed before the first check");
        foreach (var changed in new[] { app, reduced, initial with { Image = @"C:\Changed\Example.exe" } })
            expect(!Perform(reduce, initial, changed).Success && !steps.Contains("set"),
                "never overwrite a priority or identity change during the prompt");
        foreach (var action in new[] { reduce, end })
        {
            var cancelled = Perform(action, initial, initial, consent: false);
            expect(!cancelled.Success && cancelled.Message.Contains("cancelled") &&
                steps.SequenceEqual(["query", "inspect", "confirm", "dispose"]), "background cancellation requests no write access");
            expect(!Perform(action, initial, initial, reduced, sent: false).Success && steps.Count(x => x is "set" or "terminate") == 1,
                "a declined background request is never retried");
        }
        expect(Perform(reduce, initial, initial, reduced).Success && steps.SequenceEqual(
            ["query", "inspect", "confirm", "BelowNormal", "inspect", "set", "inspect", "dispose", "dispose"]),
            "confirm before requesting priority access and verify the new class on the same handle");
        expect(Perform(restore, reduced, reduced, initial).Success && !steps.Contains("terminate"),
            "restore normal priority without requesting an end task");
        foreach (var stale in new Evidence?[] { null, initial, reduced with { Started = 456789 } })
            expect(!Perform(reduce, initial, initial, stale).Success, "never claim a change without verified readback");
        expect(Perform(end, initial, initial).Success && steps.SequenceEqual(
            ["query", "inspect", "confirm", "EndTask", "inspect", "terminate", "dispose", "dispose"]),
            "a single background end request uses the freshly verified handle");
    }

    private sealed class FakeBackground(BackgroundAction? permission, Evidence? sample, Evidence? after,
        List<string> steps, bool sent) : ProcessActions.IBackgroundTarget
    {
        private bool _changed;
        public Evidence? Inspect() { steps.Add("inspect"); return _changed ? after : sample; }
        public bool Request(Evidence verified, bool endTask)
        {
            if (!endTask || permission != BackgroundAction.EndTask || !ReferenceEquals(sample, verified))
                throw new Exception("Unexpected end request");
            steps.Add("terminate");
            return sent;
        }
        public bool SetPriority(Evidence verified, uint priority)
        {
            if (!ReferenceEquals(sample, verified) ||
                (permission, priority) is not ((BackgroundAction.BelowNormal, 0x4000) or (BackgroundAction.Normal, 0x20)))
                throw new Exception("Unexpected priority request");
            steps.Add("set");
            _changed = sent;
            return sent;
        }
        public void Dispose() => steps.Add("dispose");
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
