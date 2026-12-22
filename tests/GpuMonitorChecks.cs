using System;
using System.Diagnostics;
using System.Linq;
using Counter = Daybreak.GpuMonitor.Counter;
using Reading = Daybreak.ProcessMonitor.Reading;

namespace Daybreak;

internal static class GpuMonitorChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        // Synthetic PDH rows only. No driver, native query or process enumeration is needed.
        const string a = "pid_42_luid_0x00000000_0x000000AF_phys_0_eng_1_engtype_3D";
        const string b = "pid_98_luid_0x00000000_0x000000af_phys_0_eng_1_engtype_3D";
        const string copy = "pid_42_luid_0x00000000_0x000000AF_phys_0_eng_2_engtype_Copy";
        const long since = 2000;
        var sample = GpuMonitor.Aggregate([new(a, 32), new(b, 26, 1), new(copy, 43)], since)!;
        expect(sample.Total == 58, "sum processes on the same GPU engine before selecting the busiest one");
        expect(sample.ForProcess(42, 100, 100) == 43 && sample.ForProcess(98, 200, 200) == 26,
            "process GPU is the busiest engine for that PID, including new valid PDH data");
        expect(sample.ForProcess(99, 100, 100) == null, "missing PID is unknown");
        expect(sample.ForProcess(42, null, 100) == null && sample.ForProcess(42, 100, null) == null,
            "both process observations require a known creation time");
        expect(sample.ForProcess(42, 101, 100) == null && sample.ForProcess(42, 2001, 2001) == null,
            "reject PID reuse and processes born partway through the collection interval");

        var separate = GpuMonitor.Aggregate([
            new(a, 27), new(a.Replace("phys_0", "phys_1"), 28),
            new(a.Replace("0x00000000", "0x00000001"), 29),
            new(a.Replace("0x000000AF", "0x000000B0"), 30)], since)!;
        expect(separate.Total == 30 && separate.ForProcess(42, 1, 1) == 30,
            "different physical devices and both halves of the adapter LUID stay distinct");
        var busy = GpuMonitor.Aggregate([new(a, 60), new(a + "#1", 20), new(b, 30)], since)!;
        expect(busy.Total == 100 && busy.ForProcess(42, 1, 1) == 80,
            "sum contexts sharing a single engine and cap reported utilisation");
        expect(GpuMonitor.Aggregate([], since) == null, "empty GPU data is unavailable");
        Counter[] invalid = [new(a, double.NaN), new(a, double.PositiveInfinity), new(a, -1),
            new(a, 87, 0xC0000BC6), new("_Total", 90), new("pid_42", 13),
            new(a.Replace("pid_42", "pid_-1"), 80), new(a.Replace("0x000000AF", "invalid"), 80),
            new(a.Replace("phys_0", "phys_"), 80), new(a.Replace("eng_1", "eng_X"), 80)];
        expect(GpuMonitor.Aggregate(invalid, since) == null, "ignore missing, invalid and malformed GPU counters");
        var zero = GpuMonitor.Aggregate([new(b, 0), .. invalid], since)!;
        expect(zero.Total == 0 && zero.ForProcess(98, 100, 100) == 0 && zero.ForProcess(42, 100, 100) == null,
            "only a measured zero is displayed as zero");

        using var monitor = new ProcessMonitor();
        long second = Stopwatch.Frequency;
        var first = new Reading(42, "Codex.exe", 100, 0, 1024, 4);
        var other = first with { Id = 98, Started = 200 };
        expect(monitor.Calculate([first, other], second, 4, sample).All(p => p.Gpu == null),
            "first snapshot does not attach GPU readings without a baseline");
        var rows = monitor.Calculate([other, first], 2 * second, 4, sample);
        expect(rows[0].Gpu == 26 && rows[1].Gpu == 43, "same-name processes match by PID and creation time, independent of row order");
        rows = monitor.Calculate([first with { Started = 300 }, other with { Started = null }], 3 * second, 4, sample);
        expect(rows.All(p => p.Gpu == null), "reused and inaccessible PIDs cannot inherit previous GPU activity");
        var next = first with { Started = 300 };
        expect(monitor.Calculate([next], 4 * second, 4).Single() is { Gpu: null, Cpu: 0, WorkingSet: 1024 },
            "missing GPU provider leaves CPU and memory usable");
        monitor.Calculate([], 5 * second, 4, sample);
        expect(monitor.Calculate([next], 6 * second, 4, sample).Single().Gpu == null,
            "a departed process cannot carry GPU attribution across a sampling gap");
    }
}
