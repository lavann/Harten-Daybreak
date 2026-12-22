using System;
using System.Diagnostics;
using System.Linq;
using Reading = Daybreak.ProcessMonitor.Reading;

namespace Daybreak;

internal static class ProcessMonitorChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        // Use synthetic counters only. Neither the Windows process list nor live CPU usage is needed.
        const long second = TimeSpan.TicksPerSecond;
        long clock = Stopwatch.Frequency;
        var monitor = new ProcessMonitor();
        var first = new Reading(101, "Worker.exe", 1000, 5 * second, 123456, 7);
        var other = first with { Id = 102, Started = 2000, CpuTicks = 0 };
        var rows = monitor.Calculate([first with { Id = 0 }, first, other], clock, 4);
        expect(rows.Count == 2 && rows.All(r => r.Id != 0 && r.Cpu == null), "skip idle and wait for two readings");
        expect(rows[0] is { Id: 101, Name: "Worker.exe", Started: 1000, WorkingSet: 123456, Threads: 7 },
            "preserve identity and byte and thread counters");

        rows = monitor.Calculate([other with { CpuTicks = 2 * second }, first with { CpuTicks = 6 * second }], 3 * clock, 4);
        expect(rows[0].Cpu == 25 && rows[1].Cpu == 12.5, "normalise CPU across logical processors independently of name and order");
        var reused = first with { Started = 3000, CpuTicks = 10 * second };
        expect(monitor.Calculate([reused], 4 * clock, 4).Single().Cpu == null, "PID reuse resets the baseline even if CPU increased");
        expect(monitor.Calculate([reused], 5 * clock, 4).Single().Cpu == 0, "unchanged counters are measured zero");
        expect(monitor.Calculate([reused with { CpuTicks = 20 * second }], 6 * clock, 4).Single().Cpu == 100,
            "bound the displayed CPU percentage");
        expect(monitor.Calculate([reused], 7 * clock, 4).Single().Cpu == null, "counter regression is unknown");

        var inaccessible = new Reading(101, "Worker.exe", null, null, null, 3);
        expect(monitor.Calculate([inaccessible], 8 * clock, 4).Single() is { Started: null, WorkingSet: null, Cpu: null, Threads: 3 },
            "show the available metadata for a protected process");
        expect(monitor.Calculate([reused], 9 * clock, 4).Single().Cpu == null, "inaccessible counters interrupt sampling");
        expect(monitor.Calculate([], 10 * clock, 4).Count == 0 &&
            monitor.Calculate([reused], 11 * clock, 4).Single().Cpu == null, "exited processes leave no stale counters");
        expect(monitor.Calculate([reused], 11 * clock, 4).Single().Cpu == null, "ignore a zero-length interval");
        expect(monitor.Calculate([reused], 12 * clock, 8).Single().Cpu == null, "allow processor capacity to change");
        expect(monitor.Calculate([reused], 13 * clock, 0).Single().Cpu == null, "missing processor count is unknown");
        expect(monitor.Calculate([first with { Started = null }], 14 * clock, 4).Single().Cpu == null &&
            monitor.Calculate([first with { Started = null }], 15 * clock, 4).Single().Cpu == null,
            "never estimate CPU for an unverified process identity");
    }
}
