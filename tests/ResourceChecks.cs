using System;
using System.Collections.Generic;
using System.Linq;

namespace Daybreak;

internal static class ResourceChecks
{
    internal static void Run(Action<bool,string> expect)
    {
        const long m = ResourceLine.MiB;
        var budget = new MemoryBudget(3000*m, 16000*m, 9600*m, 10000*m);
        expect(budget.HighCommit && !budget.LowRam && budget.Critical && budget.Remaining == 400*m,
            "commit pressure is visible even when plenty of physical RAM is free");
        expect((budget with { Committed=6000*m, Available=1400*m }) is { LowRam:true, HighCommit:false, Critical:false } &&
            (budget with { Committed=11000*m }).Remaining == 0,
            "physical and commit thresholds are separate and remaining capacity cannot go negative");
        var reader = new ResourceAdvice();
        var now = DateTimeOffset.UnixEpoch;
        ProcessRow Row(int pid, string name, long? ram, long? commit, long? start = 8) =>
            new(pid, name, 1, 500*m, 1, start, null, true, 32, ram*m, commit*m);
        ResourceReport Read(int second, ProcessRow[] rows, Dictionary<int,string>? services) =>
            reader.Read(new(new(rows, 10, 20, now.AddSeconds(second)), null, services));

        var main = Row(101,"Steam.exe",30,80);
        var covered = new ResourceAdvice();
        ResourceLine SlowLine(int second) => covered.Read(new(new([main],10,20,now.AddSeconds(second)),null,null),30).Lines.Single();
        expect(SlowLine(0).Change == null && SlowLine(30).Seconds == 30 && SlowLine(70).Change == null,
            "planned covered samples retain history, missed samples reset it");
        var helper = Row(102,"steamwebhelper.exe",50,140);
        var service = Row(103,"steam.exe",22,66);
        var sample = Read(0, [main, helper, helper, service, Row(104,"codex.exe",222,333),
            Row(105,"node.exe",31,51), Row(106,"chrome.exe",20,150), Row(107,"other.exe",0,2)],
            new() { [103]="Example service A · Example service B" });
        expect(sample.Lines.Length == 6 && sample.OptionalRam == 80*m &&
            sample.Lines.Single(l => l.Kind == ResourceKind.Optional) is { Count: 2, Eligible.Length: 2, Cpu: 2 },
            "one PID contributes once and associated app helpers share the estimate");
        expect(sample.Lines.Single(l => l.Kind == ResourceKind.Service) is { Count: 1, Eligible.Length: 0, Ram: 22*m },
            "one shared service host is displayed once and never eligible");
        expect(sample.Lines.Where(l => l.Kind != ResourceKind.Optional).All(l => l.Eligible.Length == 0) &&
            sample.Lines.Count(l => l.Kind == ResourceKind.Keep) == 2,
            "developer tools, browsers and unknowns stay outside focus");
        expect(!ResourceAdvice.Optional("steamservice.exe") && !ResourceAdvice.Optional("codex-steam.exe") &&
            !ResourceAdvice.Optional("MsMpEng.exe") && !ResourceAdvice.Optional("firefox.exe"),
            "no fuzzy matches, system services or browsers in the optional list");
        expect(Read(1,[main],null).Lines.Single().Eligible.Length == 0, "missing service data disables focus");
        expect(Read(2,[main with { PrivateRam=null },helper],new()).OptionalRam == null,
            "a missing private working set cannot inflate savings with shared working sets");
        expect(Read(3,[main with { Priority=0x4000 },helper with { IsBackground=false }],new())
            .Lines.Single().Eligible.Length == 0, "already lowered and windowed apps are ineligible");
        ResourceLine Line(int second, int commit, long? start=8) =>
            Read(second, [Row(201,"Build.exe",30,commit,start)], new()).Lines.Single();
        for (int i=0; i<6; i++) expect(!Line(10+i*10, 100+i*20).Growing, "short spike is not a growth warning");
        expect(Line(70,220) is { Growing:true, Change:120*m, Seconds:60 }, "growth requires elapsed time and multiple increases");
        expect(Line(80,240,9).Change == null && Line(90,245,null).Change == null,
            "PID reuse or unknown identity clears the trend");
        Line(100,10);
        expect(Line(140,170).Change == null, "a gap resets the baseline");
        for (int i=1;i<=35;i++) Line(140+i*10,170);
        expect(Line(500,300) is { Growing:false, Seconds:300 }, "history bounded to five minutes and one jump is not a trend");
        expect(Read(510,[main,helper],new()).Lines.Single().Change == null &&
            Read(520,[main],new()).Lines.Single().Change == null, "changes in group membership restart history");
        ResourceLine RamLine(int second, long? ram) =>
            Read(second,[Row(301,"Worker.exe",ram,256)],new()).Lines.Single();
        for (int i=0;i<6;i++) RamLine(530+i*10,10+i*20);
        expect(RamLine(590,100) is { RamChange:90*m, PeakRam:110*m, Change:0, RamRising:true, Growing:false },
            "a rising private working set is distinct from rising commit and preserves its peak");
        RamLine(600,null);
        expect(RamLine(610,205).RamChange == null && !RamLine(620,206).RamRising,
            "missing RAM samples do not become zero or a misleading trend");
        expect(RamLine(670,20) is { RamChange:null, PeakRam:20*m }, "a long pause resets RAM history");
    }
}
