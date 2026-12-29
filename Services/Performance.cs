using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Daybreak;

// Measured on demand. Closing or minimising the dashboard releases its
// baseline, so suspended time never produces a misleading CPU sample.
internal readonly record struct ProcessCost(int Pid, long Stamp, long CpuTicks, long Working, long Private, int Handles)
{
    internal double? CpuSince(ProcessCost? before, int cores, long frequency)
    {
        if (before is not { } old || old.Pid != Pid || old.Stamp >= Stamp || old.CpuTicks > CpuTicks ||
            cores <= 0 || frequency <= 0) return null;
        double elapsed = (double)(Stamp - old.Stamp) / frequency;
        if (elapsed > 12) return null;
        return Math.Clamp(100d * (CpuTicks - old.CpuTicks) / TimeSpan.TicksPerSecond / elapsed / cores, 0, 100);
    }

    internal static ProcessCost? Read(int id)
    {
        // A Process.WorkingSet64 refresh may enumerate the entire system.
        // Read just the current process or the known guard through one handle.
        using var handle = OpenProcess(0x1000, false, id);
        if (handle.IsInvalid) return null;
        if (id != Environment.ProcessId)
        {
            var path = new StringBuilder(1024);
            int length = path.Capacity;
            if (!QueryFullProcessImageNameW(handle, 0, path, ref length) ||
                !string.Equals(path.ToString(), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return null;
        }
        if (!K32GetProcessMemoryInfo(handle, out var memory, Marshal.SizeOf<Memory>()) ||
            !GetProcessTimes(handle, out _, out _, out long kernel, out long user) ||
            !GetProcessHandleCount(handle, out int handles)) return null;
        return new(id, Stopwatch.GetTimestamp(),kernel+user,(long)memory.WorkingSet,(long)memory.PrivateUsage,handles);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Memory
    {
        public uint Size, Faults;
        public nuint PeakWorkingSet, WorkingSet, PeakPaged, Paged, PeakNonPaged, NonPaged,
            Pagefile, PeakPagefile, PrivateUsage;
    }
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle handle, int flags, StringBuilder path, ref int count);
    [DllImport("kernel32.dll")] private static extern bool K32GetProcessMemoryInfo(SafeProcessHandle handle, out Memory value,int size);
    [DllImport("kernel32.dll")] private static extern bool GetProcessHandleCount(SafeProcessHandle handle, out int count);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle handle,out long created,out long exited,out long kernel,out long user);
}

internal sealed record PerformanceReading(DateTimeOffset At, double? SystemCpu, double? SystemRam, ProcessCost Main,
    double? Cpu, ProcessCost? Guard, double? GuardCpu, long Managed, long Allocated)
{
    internal double? TotalCpu => Guard == null ? Cpu : Cpu + GuardCpu;
    internal long Working => Main.Working + (Guard?.Working ?? 0);
    internal long Private => Main.Private + (Guard?.Private ?? 0);
    internal int Handles => Main.Handles + (Guard?.Handles ?? 0);
}

// Cache slow disk/network readings separately from the much cheaper CPU
// and physical memory gauges. Never slow a faster explicit work profile.
internal static class MeterSchedule
{
    internal static bool Detailed(long now, long? last, bool visible, bool profile) =>
        visible && (profile || last == null || now < last || now - last >= 8000);
}

internal sealed class PerformanceSampler
{
    private readonly MachineMeter _system = new();
    private ProcessCost? _main, _guard;

    internal PerformanceReading? Read(int? guardId)
    {
        using var cpuScope = DaybreakCpu.Measure(CpuArea.Diagnostics);
        var main = ProcessCost.Read(Environment.ProcessId);
        if (!main.HasValue) return null;
        var guard = guardId is int id && id != Environment.ProcessId ? ProcessCost.Read(id) : null;
        var system = _system.SampleCpuMemory();
        var sample = new PerformanceReading(DateTimeOffset.Now,system.Cpu,system.Memory,main.Value,
            main.Value.CpuSince(_main, Environment.ProcessorCount, Stopwatch.Frequency),guard,
            guard?.CpuSince(_guard, Environment.ProcessorCount, Stopwatch.Frequency),
            GC.GetTotalMemory(false), GC.GetTotalAllocatedBytes(false));
        _main = main;
        _guard = guard;
        return sample;
    }
}
