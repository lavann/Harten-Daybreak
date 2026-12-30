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
        expect(CpuThreads.Classify(true, null) == CpuArea.Graphics && CpuThreads.Classify(false,null) == null &&
            CpuThreads.Classify(false,"WPF render guess") == null, "graphics requires a confirmed thread origin");
        expect(CpuThreads.Classify(false,".NET TP Worker") == null &&
            CpuThreads.Classify(false,"Daybreak notification area") == null &&
            CpuThreads.Classify(false,".NET Finalizer") == CpuArea.Runtime &&
            CpuThreads.Classify(false,"Daybreak desktop shortcuts") == CpuArea.Shortcuts,
            "threads with measured worker sections are excluded from dedicated thread counts");
        var split = CpuReport.Build(new(150,1000), new(50,300), [new(10,100)], [1], TimeSpan.FromMinutes(1),
            false, new System.Collections.Generic.Dictionary<CpuArea,CpuUse>
            { [CpuArea.Graphics] = new(40,400), [CpuArea.Runtime] = new(0,50) });
        expect(!split.Partial && split.Parts.Sum(p => p.Percent) == 100 && split.Parts[0].Area == CpuArea.Graphics &&
            split.Parts.Single(p => p.Area == CpuArea.Other).Usage == new CpuUse(50,150),
            "dedicated thread time and cycles are each subtracted once");
        expect(RefreshSchedule.Mode(false,59999) == ViewActivity.Live &&
            RefreshSchedule.Mode(false,60000) == ViewActivity.Idle &&
            RefreshSchedule.Mode(true,0) == ViewActivity.Covered, "inactivity threshold and foreground cover");
        var gate = new RefreshSchedule();
        expect(gate.Due(0,2,ViewActivity.Live) && !gate.Due(1000,2,ViewActivity.Live) &&
            gate.Due(2000,2,ViewActivity.Live), "normal visible cadence");
        expect(!gate.Due(4000,2,ViewActivity.Idle) && gate.Due(8000,2,ViewActivity.Idle) &&
            !gate.Due(10000,2,ViewActivity.Covered) && gate.Due(20000,2,ViewActivity.Covered) &&
            gate.Due(20001,2,ViewActivity.Live), "throttle, then wake without waiting for a slow sample");
        expect(gate.Due(21000,10,ViewActivity.Idle) && !gate.Due(29000,10,ViewActivity.Idle) &&
            gate.Due(31000,10,ViewActivity.Idle) && !gate.Due(41000,10,ViewActivity.Covered) &&
            gate.Due(61000,10,ViewActivity.Covered), "respect slower profile and covered memory cadence");
        gate.Reset();
        expect(gate.Due(61001,10,ViewActivity.Covered) && gate.Due(1,10,ViewActivity.Covered),
            "reopening and clock regression always get a fresh sample");
        expect(!gate.Due(10001,10,ViewActivity.Covered) && gate.Due(20001,10,ViewActivity.Live) &&
            gate.Seconds == 10 && gate.SampleSpacing == 30 && gate.Due(30001,10,ViewActivity.Live) &&
            gate.SampleSpacing == 10, "a partial covered interval survives reveal without relaxing later gap checks");
        if (!OperatingSystem.IsWindows()) return;
        // A named worker can exit between samples, e.g. after startup.
        // Its measured cycles must survive both exit and rediscovery.
        using (var loaded = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            var worker = new Thread(() =>
            {
                Thread.SpinWait(100000);
                loaded.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            }) { Name = "Daybreak desktop shortcuts", IsBackground = true };
            worker.Start();
            expect(loaded.Wait(TimeSpan.FromSeconds(5)), "named worker ready");
            var inventory = new CpuThreads(false);
            var whileRunning = inventory.Read(0)[CpuArea.Shortcuts];
            release.Set();
            expect(worker.Join(5000) && whileRunning.Cycles > 0, "named worker exit");
            // Windows can still provide the final reading just after Join.
            expect(inventory.Read(1).TryGetValue(CpuArea.Shortcuts,out var afterExit) &&
                afterExit.Since(whileRunning) != null,
                $"completed thread CPU remains attributed until reset ({whileRunning} to {afterExit})");
            expect(inventory.Read(30000)[CpuArea.Shortcuts] == afterExit &&
                inventory.Read(60000)[CpuArea.Shortcuts] == afterExit,
                "rediscovery cannot drop or duplicate completed work");
            expect(!new CpuThreads(true).Read(Environment.TickCount64).ContainsKey(CpuArea.Shortcuts),
                "a new interval discards completed CPU totals");
        }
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
        expect(DaybreakCpu.Snapshot() is { } fresh && fresh.Parts.Length >= 2 &&
            fresh.Parts.All(p => p.Calls == 0),"restart clears completed sections while live threads can still run");
    }
}
