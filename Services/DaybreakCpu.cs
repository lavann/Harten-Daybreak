using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Daybreak;

internal enum CpuArea
{
    Agents, Windows, Meters, Index, Search, Files, Catalogue, Tray, Diagnostics, Interface, Other,
    Graphics, Runtime, Shortcuts
}

// CPU time and cycles are separate Windows counters. Never convert cycles to milliseconds.
internal readonly record struct CpuUse(long Ticks, ulong Cycles)
{
    internal CpuUse? Since(CpuUse earlier) => Ticks >= earlier.Ticks && Cycles >= earlier.Cycles
        ? new(Ticks - earlier.Ticks, Cycles - earlier.Cycles) : null;
    internal static CpuUse Plus(CpuUse a, CpuUse b) => new(a.Ticks + b.Ticks, a.Cycles + b.Cycles);
}

internal sealed record CpuPart(CpuArea Area, CpuUse Usage, long Calls, double? Percent)
{
    public string Label => Area switch
    {
        CpuArea.Interface => "Interface thread",
        CpuArea.Agents => "Agent updates",
        CpuArea.Windows => "Window discovery",
        CpuArea.Meters => "Desktop meters",
        CpuArea.Index => "Search indexing",
        CpuArea.Search => "Search queries",
        CpuArea.Files => "Files and folders",
        CpuArea.Catalogue => "App list and icons",
        CpuArea.Tray => "Tray processing",
        CpuArea.Diagnostics => "Resource sampling",
        CpuArea.Graphics => "WPF rendering",
        CpuArea.Runtime => ".NET maintenance",
        CpuArea.Shortcuts => "Desktop shortcuts",
        _ => "Other threads"
    };
    public string Time => Usage.Ticks > 0 ? $"{Usage.Ticks / 10000d:N1} ms" : Usage.Cycles > 0 ? "<1 tick" : "0 ms";
    public string Share => Percent switch { null => "—", > 0 and < .1 => "<0.1%", _ => $"{Percent:N1}%" };
    public double Fraction => (Percent ?? 0) / 100;
    public string Count => Calls == 0 ? "—" : Calls.ToString("N0");
    public string Description => $"{Label}, {Time} processor time, {Share} of cycles, {Count} worker calls";
}

internal sealed record CpuReport(CpuUse Total, TimeSpan Duration, CpuPart[] Parts, bool Partial)
{
    internal static CpuReport Build(CpuUse process, CpuUse ui, IReadOnlyList<CpuUse> work, IReadOnlyList<long> calls,
        TimeSpan duration, bool incomplete, IReadOnlyDictionary<CpuArea,CpuUse>? dedicated = null)
    {
        var measured = ui;
        if (dedicated != null)
            foreach (var use in dedicated.Values) measured = CpuUse.Plus(measured,use);
        for (int i = 0; i < work.Count; i++) measured = CpuUse.Plus(measured,work[i]);
        // Windows updates time in ticks and samples threads separately. If the
        // counters straddle a boundary, don't manufacture a negative remainder.
        var other = new CpuUse(Math.Max(0,process.Ticks-measured.Ticks),
            process.Cycles >= measured.Cycles ? process.Cycles-measured.Cycles : 0);
        bool outside = process.Cycles < measured.Cycles;
        var rows = new List<CpuPart>();
        void Add(CpuArea area, CpuUse use, long count) => rows.Add(new(area,use,count,
            process.Cycles == 0 || outside ? null : 100d*use.Cycles/process.Cycles));
        Add(CpuArea.Interface,ui,0);
        if (dedicated != null)
            foreach (var (area,use) in dedicated) Add(area,use,0);
        for (int i=0; i<work.Count; i++)
            if (calls[i] > 0) Add((CpuArea)i,work[i],calls[i]);
        Add(CpuArea.Other,other,0);
        return new(process,duration,rows.OrderByDescending(x=>x.Usage.Cycles).ToArray(),
            incomplete || outside || process.Ticks < measured.Ticks);
    }
}

// One fixed-size collection of anonymous counters per process. No sampler
// thread, call stacks, document names, prompts or process inventory required.
internal static class DaybreakCpu
{
    internal sealed class Period(CpuUse process, CpuUse ui, bool reset)
    {
        internal readonly CpuUse Process = process, Ui = ui;
        internal readonly long Start = Stopwatch.GetTimestamp();
        internal readonly CpuThreads Threads = new(reset);
        internal readonly CpuUse[] Work = new CpuUse[(int)CpuArea.Interface];
        internal readonly long[] Calls = new long[(int)CpuArea.Interface];
        internal bool Incomplete;
    }

    private static Period? _current;
    [ThreadStatic] private static bool _uiThread;
    [ThreadStatic] private static bool _inside;

    // Launch uses process-lifetime totals. Discovery waits until a CPU panel
    // is actually read. Only a manual reset needs a per-thread baseline.
    internal static void Launch()
    {
        _uiThread = true;
        Volatile.Write(ref _current, new Period(default,default,false));
    }

    internal static void Restart()
    {
        _uiThread = true;
        Volatile.Write(ref _current, ReadThread() is { } ui && ReadProcess() is { } process ? new Period(process,ui,true) : null);
    }

    internal static CpuReport? Snapshot()
    {
        var period = Volatile.Read(ref _current);
        if (!_uiThread || period == null) return null;
        var dedicated = period.Threads.Read(Environment.TickCount64);
        lock (period)
        {
            if (ReadThread()?.Since(period.Ui) is not { } ui ||
                ReadProcess()?.Since(period.Process) is not { } total) return null;
            return CpuReport.Build(total,ui,period.Work,period.Calls,
                Stopwatch.GetElapsedTime(period.Start),period.Incomplete,dedicated);
        }
    }

    // Synchronous sections only. Nested work on one thread belongs to the
    // outer section. Parallel workers measure their own CPU independently.
    internal static Scope Measure(CpuArea area)
    {
        var period = Volatile.Read(ref _current);
        if (period == null || _uiThread || _inside) return default;
        if (ReadThread() is not { } start) { lock (period) period.Incomplete = true; return default; }
        _inside = true;
        return new Scope(period,area,start);
    }

    internal readonly ref struct Scope(Period? period, CpuArea area, CpuUse before)
    {
        public void Dispose()
        {
            if (period == null) return;
            _inside = false;
            if (period != Volatile.Read(ref _current)) return;
            var used = ReadThread()?.Since(before);
            lock (period)
            {
                if (used == null) { period.Incomplete = true; return; }
                period.Work[(int)area] = CpuUse.Plus(period.Work[(int)area], used.Value);
                period.Calls[(int)area]++;
            }
        }
    }

    private static CpuUse? ReadThread() =>
        GetThreadTimes(-2,out _,out _,out long kernel,out long user) && QueryThreadCycleTime(-2,out ulong cycles)
            ? new(kernel + user, cycles) : null;

    private static CpuUse? ReadProcess() =>
        GetProcessTimes(-1,out _,out _,out long kernel,out long user) && QueryProcessCycleTime(-1,out ulong cycles)
            ? new(kernel + user, cycles) : null;

    [DllImport("kernel32.dll")] private static extern bool GetThreadTimes(nint thread,out long start,out long stop,out long kernel,out long user);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(nint process,out long start,out long stop,out long kernel,out long user);
    [DllImport("kernel32.dll")] private static extern bool QueryThreadCycleTime(nint thread,out ulong cycles);
    [DllImport("kernel32.dll")] private static extern bool QueryProcessCycleTime(nint process,out ulong cycles);
}
