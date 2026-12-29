using System;
using System.Linq;
using System.Threading;

namespace Daybreak;

internal static class DaybreakCpuChecks
{
    internal static void Run(Action<bool,string> expect)
    {
        var report = CpuReport.Build(new(1000,10000),new(600,5000),
            [new(200,2000),new(0,1000)],[2,1],TimeSpan.FromSeconds(10),false);
        expect(report.Parts.Length == 4 && report.Parts[0].Area == CpuArea.Interface &&
            report.Parts.Single(r => r.Area == CpuArea.Other).Usage == new CpuUse(200,2000) &&
            report.Parts.Sum(r => r.Percent) == 100, "CPU work and residual reconcile independently");
        expect(report.Parts.Single(r => r.Area == CpuArea.Windows) is { Time:"<1 tick", Percent:10, Calls:1 },
            "short work can have cycles without a rounded CPU tick");
        var mismatched = CpuReport.Build(new(2,1),new(3,2),[],[],TimeSpan.Zero,false);
        expect(mismatched.Partial && mismatched.Parts.All(x => x.Percent == null) &&
            mismatched.Parts.Last().Usage == default, "mismatched readings have no fabricated percentages");
        expect(new CpuUse(1,3).Since(new(2,2)) == null && new CpuUse(4,1).Since(new(1,3)) == null,
            "regressing counters are unavailable");
        if (!OperatingSystem.IsWindows()) return;
        DaybreakCpu.Restart();
        using var began = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            using (DaybreakCpu.Measure(CpuArea.Files))
            {
                began.Set();
                resume.Wait(TimeSpan.FromSeconds(5));
            }
            using (DaybreakCpu.Measure(CpuArea.Index))
            {
                using var nested = DaybreakCpu.Measure(CpuArea.Search);
                Thread.SpinWait(100000);
            }
        }) { IsBackground=true };
        thread.Start();
        bool ready = began.Wait(TimeSpan.FromSeconds(5));
        DaybreakCpu.Restart();
        resume.Set();
        expect(ready && thread.Join(5000), "CPU fixture completed");
        var current = DaybreakCpu.Snapshot();
        expect(current != null && current.Parts.Any(p => p.Area==CpuArea.Index && p.Calls==1 && p.Usage.Cycles>0) &&
            !current.Parts.Any(p => p.Area is CpuArea.Search or CpuArea.Files),
            "worker scopes never double count nested work or cross a reset");
        DaybreakCpu.Restart();
        expect(DaybreakCpu.Snapshot()?.Parts.Length == 2,"restart clears only the anonymous CPU sample");
    }
}
