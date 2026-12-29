using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

// No native process APIs or files. Each fixture uses its own in-memory process table.
internal static class WorkPrioritiesChecks
{
    private const uint Normal = 0x20, Below = 0x4000;
    private static readonly WorkApp One = WorkApp.FromImage(@"C:\Fictional\Example.exe");
    private static readonly WorkApp Other = WorkApp.FromImage(@"C:\Different\Example.exe");

    internal static void Run(Action<bool, string> expect)
    {
        expect(One.Valid && Other.Valid && One.Name == Other.Name && !One.Matches(Other),
            "same file names at different locations are distinct");
        expect(One.Matches(WorkApp.FromImage(@"c:\fictional\EXAMPLE.EXE")), "path identity ignores casing");
        expect(!JsonSerializer.Serialize(One).Contains("Fictional"), "profile includes no executable path");
        foreach (var invalid in new[]
        {
            One with { Name = "Example" }, One with { Name = @"D:\Example.exe" }, One with { Name = "x\n.exe" },
            One with { ImageKey = new string('g', 64) }, One with { ImageKey = One.ImageKey[..63] },
            One with { ImageKey = null! }, One with { Name = null! }
        }) expect(!invalid.Valid, "malformed app record rejected");

        var table = new Table();
        var a = table.Add(101, One);
        var b = table.Add(102, Other);
        var manager = new WorkPriorities(table);
        expect(manager.Apply([One]) == new WorkPriorityResult(1, 0, 0, 0) && a.Priority == Below && b.Priority == Normal,
            "only the exact chosen executable is lowered");
        expect(manager.Apply([One]) == new WorkPriorityResult(0, 0, 0, 0) && table.Writes.Count == 1,
            "a shared profile selection retains the current setting without another write");
        expect(manager.Apply([Other]) == new WorkPriorityResult(1, 0, 1, 0) &&
            table.Writes.SequenceEqual([(101, Below), (101, Normal), (102, Below)]),
            "switch restores prior changes before making new ones");
        b.Background = false;
        expect(manager.Clear() == new WorkPriorityResult(0, 0, 1, 0) && b.Priority == Normal,
            "our own change can be restored after a process gains a window");
        expect(manager.Clear() == new WorkPriorityResult(0, 0, 0, 0) && table.Writes.Count == 4,
            "repeated reset does not write again");

        table = new Table();
        manager = new WorkPriorities(table);
        table.Add(201, One, priority: Below);
        table.Add(202, One, priority: 0x40);
        table.Add(203, One, priority: 0x80);
        table.Add(204, One).Background = false;
        table.Add(205, One).Eligible = false;
        expect(manager.Apply([One, Other]) is { Lowered: 0, Skipped: 4 } && table.Writes.Count == 0,
            "skip missing, visible, protected and non-Normal processes");
        expect(manager.Clear().Restored == 0 && table.Writes.Count == 0, "never own an existing Below normal setting");
        expect(manager.Apply([One with { Name = "Another.exe" }]).Lowered == 0 && table.Writes.Count == 0,
            "a name and image mismatch is not authority to act");
        a = table.Add(206, One);
        b = table.Add(207, One);
        expect(manager.Apply([One, One]).Lowered == 0 && table.Writes.Count == 0, "duplicate selections cannot multiply writes");
        expect(manager.Apply([One]).Lowered == 2 && a.Priority == Below && b.Priority == Below,
            "track separate instances of the selected executable");
        a.Priority = Normal;
        b.Priority = 0x8000;
        expect(manager.Apply([One]).Lowered == 0 && manager.Clear().Restored == 0 && table.Writes.Count == 2,
            "respect user changes on reapply and clear");
        expect(a.Priority == Normal && b.Priority == 0x8000, "external priorities are left intact");

        table = new Table();
        manager = new WorkPriorities(table);
        table.Add(301, One);
        table.Add(302, One);
        table.Add(303, One);
        manager.Apply([One]);
        table.Rows.Remove(301);
        table.Add(302, One, started: 1235, priority: Below);
        table.Add(303, Other, priority: Below);
        expect(manager.Clear().Restored == 0 && table.Writes.Count == 3, "exit, PID reuse and image replacement block undo");
        expect(manager.Clear().Pending == 0, "retire exited instances permanently");

        table = new Table();
        manager = new WorkPriorities(table);
        a = table.Add(401, One);
        table.BeforeWrite = () => a.Background = false;
        expect(manager.Apply([One]) is { Lowered: 0, Skipped: 1 } && a.Priority == Normal,
            "a newly visible process is rejected on the final check");
        a.Background = true;
        table.Unconfirmed = true;
        expect(manager.Apply([One]) is { Pending: 1, Lowered: 0 } && a.Priority == Below,
            "an accepted write with missing verification still needs cleanup");
        table.Unconfirmed = false;
        a.Readable = false;
        expect(manager.Clear().Pending == 1 && a.Priority == Below, "temporarily unreadable process remains pending");
        a.Readable = true;
        a.Eligible = false;
        expect(manager.Clear().Pending == 1 && a.Priority == Below, "never restore without current security eligibility");
        a.Eligible = true;
        expect(manager.Clear() is { Restored: 1, Pending: 0 } && a.Priority == Normal,
            "a later reset can finish safe recovery");

        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        table.BeforeWrite = () =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
        };
        var apply = Task.Run(() => manager.Apply([One]));
        expect(entered.Wait(TimeSpan.FromSeconds(5)), "synthetic write is in flight");
        var shutdown = Task.Run(manager.Shutdown);
        release.Set();
        expect(apply.GetAwaiter().GetResult().Lowered == 1 && shutdown.GetAwaiter().GetResult().Restored == 1 &&
            a.Priority == Normal, "shutdown serializes with a pending apply");
        expect(manager.Apply([One]).Lowered == 0 && a.Priority == Normal, "late work cannot run after shutdown");

        table = new Table();
        manager = new WorkPriorities(table);
        var launcher = WorkApp.FromImage(@"C:\Fictional\steam.exe");
        var approved = new ProcessRow(601, launcher.Name, 0, 0, 1, 1234, IsBackground:true, Priority:Normal);
        a = table.Add(601, launcher);
        b = table.Add(602, launcher);
        expect(manager.Focus([approved with { Name = "codex.exe" }]).Lowered == 0 &&
            manager.Focus([approved with { Started = 1233 }]).Lowered == 0 &&
            manager.Focus([approved with { IsBackground = false }]).Lowered == 0 &&
            manager.Focus([approved, approved]).Lowered == 0 && table.Writes.Count == 0,
            "Coding focus rejects tools, stale instances, windowed rows and duplicates");
        table.BeforeWrite = () => a.Background = false;
        expect(manager.Focus([approved]).Skipped == 1 && a.Priority == Normal, "new window blocks Coding focus");
        a.Background = true;
        expect(manager.Focus([approved]).Lowered == 1 && a.Priority == Below && b.Priority == Normal,
            "Coding focus applies only to the approved PID and start time, never another copy");
        expect(manager.Shutdown().Restored == 1 && a.Priority == Normal && manager.Focus([approved]).Lowered == 0,
            "closing Task Manager undoes focus and retires its authority");
    }

    private sealed class Row(WorkProcess process, uint priority)
    {
        internal WorkProcess Process { get; } = process;
        internal uint Priority = priority;
        internal bool Background = true, Eligible = true, Readable = true;
    }

    private sealed class Table : WorkPriorities.IProcesses
    {
        internal readonly Dictionary<int, Row> Rows = [];
        internal readonly List<(int, uint)> Writes = [];
        internal Action? BeforeWrite;
        internal bool Unconfirmed;

        internal Row Add(int pid, WorkApp app, long started = 1234, uint priority = Normal) =>
            Rows[pid] = new Row(new WorkProcess(pid, started, app), priority);

        public IReadOnlyList<(WorkProcess Process, uint Priority)> Background() =>
            Rows.Values.Where(row => row.Readable && row.Background && row.Eligible)
                .Select(row => (row.Process, row.Priority)).ToArray();

        public uint? Current(WorkProcess expected)
        {
            if (!Rows.TryGetValue(expected.Pid, out var row) || row.Process != expected) return 0;
            return row.Readable ? row.Priority : null;
        }

        public WorkPriorityChange Change(WorkProcess process, bool restore)
        {
            BeforeWrite?.Invoke();
            BeforeWrite = null;
            if (Current(process) != (restore ? Below : Normal)) return WorkPriorityChange.Rejected;
            var row = Rows[process.Pid];
            if (!row.Eligible || (!restore && !row.Background)) return WorkPriorityChange.Rejected;
            row.Priority = restore ? Normal : Below;
            Writes.Add((process.Pid, row.Priority));
            return Unconfirmed ? WorkPriorityChange.Unconfirmed : WorkPriorityChange.Confirmed;
        }
    }
}
