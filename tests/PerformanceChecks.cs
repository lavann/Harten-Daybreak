using System;
using System.Diagnostics;
using System.Linq;

namespace Daybreak;

internal static class PerformanceChecks
{
    internal static void Run(Action<bool,string> expect)
    {
        var first = new ProcessCost(12, 10, 0, 1200, 800, 50);
        var next = first with { Stamp=2010, CpuTicks=TimeSpan.TicksPerSecond };
        expect(next.CpuSince(first,4,1000) == 12.5, "CPU shares use elapsed wall time and all processors");
        expect(next.CpuSince(null,4,1000) == null && next.CpuSince(first with { Pid=31 },4,1000) == null &&
            next.CpuSince(next,4,1000) == null && next.CpuSince(first,0,1000) == null &&
            next.CpuSince(first,4,1) == null, "discard the first CPU delta, restarts, sleep and invalid counters");
        var reading = new PerformanceReading(DateTimeOffset.UnixEpoch, 44, 60, first, 5, next, 1, 10, 80);
        expect(reading.TotalCpu == 6 && reading.Working == 2400 && reading.Private == 1600 && reading.Handles == 100 &&
            (reading with { Guard=null }).TotalCpu == 5 && (reading with { GuardCpu=null }).TotalCpu == null,
            "account for the guard exactly once without inventing unavailable CPU values");
        expect(MeterSchedule.Detailed(1000,null,true,false) && !MeterSchedule.Detailed(6999,1000,true,false) &&
            MeterSchedule.Detailed(9000,1000,true,false) && MeterSchedule.Detailed(3000,1000,true,true) &&
            !MeterSchedule.Detailed(3000,null,false,true), "skip the expensive probes for invisible meters, honour profiles");

        // Warm-up, then a fixed local input. The release checks bound allocation
        // and median runtime rather than depending on the runner's current load.
        const string root = @"C:\Sample";
        var data = Enumerable.Range(0,10000).Select(i => new SearchFile(root,
            $@"{root}\Projects\Studio {i:00000}.txt",DateTimeOffset.UnixEpoch,i)).ToArray();
        var matcher = new FileMatcher(data, default);
        int Find() => matcher.Find("studio",25,default).Total;
        expect(Find()==data.Length,"performance fixture verifies results before measuring");
        var elapsed = new double[7];
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i=0; i<elapsed.Length; i++)
        {
            long t = Stopwatch.GetTimestamp();
            if (Find()!=data.Length) throw new InvalidOperationException("Performance fixture missed results");
            elapsed[i]=Stopwatch.GetElapsedTime(t).TotalMilliseconds;
        }
        var bytes = (GC.GetAllocatedBytesForCurrentThread() - allocated)/elapsed.Length;
        double median = elapsed.Order().ElementAt(3);
        Console.WriteLine($"PERF search · 10,000 names · median {median:F2} ms · {bytes:N0} bytes/query");
        expect(median < 250 && bytes < 4*1024*1024, "bounded warm search latency and allocation");
        if (!OperatingSystem.IsWindows()) return;
        var sampler = new PerformanceSampler();
        expect(sampler.Read(null) is { Working: >0, TotalCpu:null },"first local reading has no CPU baseline");
        allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i=0;i<elapsed.Length;i++)
        {
            long t=Stopwatch.GetTimestamp();
            var row=sampler.Read(null);
            elapsed[i]=Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            if (row is not { Working:>0, Handles:>0 }) throw new InvalidOperationException("Counter unavailable.");
        }
        bytes=(GC.GetAllocatedBytesForCurrentThread()-allocated)/elapsed.Length;
        median=elapsed.Order().ElementAt(3);
        Console.WriteLine($"PERF sample · median {median:F2} ms · {bytes:N0} bytes/reading");
        expect(median < 10 && bytes < 64*1024, "bounded dashboard read cost");
    }
}
