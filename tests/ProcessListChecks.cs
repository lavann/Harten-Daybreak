using System;
using System.Collections.Generic;
using System.Linq;

namespace Daybreak;

internal static class ProcessListChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        ProcessRow[] sample =
        [
            new(47, "Editor.exe", 10, 1048576, 4, 100, Gpu: 33),
            new(2, "editor.exe", 5, 2097152, 2, 200, Gpu: 20),
            new(24, "Viewer.exe", 0, 1048576, 3, Gpu: 45),
            new(29, "Service.exe", null, null, 1)
        ];
        var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ProcessLine[] View(string query = "", bool group = true, ProcessSort by = ProcessSort.Memory, bool desc = true)
            => ProcessList.Build(sample, query, by, desc, expanded, group);
        var grouped = View();
        expect(grouped.Length == 3 && grouped[0] is
            { Count: 2, Cpu: 15, WorkingSet: 3145728, Threads: 6, Id: null, Expanded: false },
            "same executable names combine case-insensitively and do not invent a PID");
        expect(grouped.Last().MemoryLabel == "—" && grouped.Last().CpuLabel == "—", "inaccessible counters remain unknown");
        expect(grouped[0].Gpu == 33 && View(by: ProcessSort.Gpu).First().Id == 24 &&
            View(by: ProcessSort.Gpu, desc: false).Last().GpuLabel == "—",
            "GPU sorts by peak process load and keeps unavailable values last");
        expect(View("  47  ").Single().Id == 47 && View("4").Length == 0, "PID searches match the complete process ID");
        expect(View("eDiTor").Single().Group && View("miss").Length == 0, "process search filters before grouping");
        expanded.Add("EDITOR.exe");
        var rows = View();
        expect(rows[0].Expanded && rows[1] is { Nested: true, Id: 2 } && rows[2] is { Nested: true, Id: 47 },
            "expanded children follow the current sort");
        expect(View(group: false, by: ProcessSort.Pid, desc: false).Select(r => r.Id).SequenceEqual(new int?[] { 2, 24, 29, 47 }),
            "individual view retains all process IDs");
        expect(View(by: ProcessSort.Cpu, desc: false).Last().Id == 29 && View(by: ProcessSort.Cpu).Last().Id == 29,
            "unknown CPU stays last for both sort orders");
        expect(View(by: ProcessSort.Threads).First().Count == 2 && View(by: ProcessSort.Name).First().Id == 24,
            "threads and name sorting");
        sample[0] = sample[0] with { Cpu = null, WorkingSet = null, Gpu = null };
        expect(View("editor")[0] is { Cpu: null, WorkingSet: null, Gpu: 20 }, "missing totals stay unknown while GPU shows the highest available reading");
        sample = sample[1..];
        expect(View("editor").Single() is { Group: false, Id: 2, Started: 200 }, "exited processes leave the group immediately");
        var tools = StartIndex.Core(new Profile(), new PulseSnapshot([], DateTimeOffset.Now, null), new StartLibrary());
        expect(tools.Any(t => t.Key == "cmd:tasks" && t.Kind == "Tools") && tools.Any(t => t.Key == "cmd:taskmgr"),
            "Start keeps Windows Task Manager separate from Daybreak Task Manager");
    }
}
