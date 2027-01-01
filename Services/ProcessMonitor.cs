using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Daybreak;

internal sealed record ProcessSnapshot(IReadOnlyList<ProcessRow> Processes, double? Cpu, double? Memory,
    DateTimeOffset Timestamp, double? Gpu = null);

// WorkingSet is in bytes. Started is the creation FILETIME, used to distinguish recycled process IDs.
internal sealed record ProcessRow(int Id, string Name, double? Cpu, long? WorkingSet, int? Threads, long? Started = null,
    double? Gpu = null, bool IsBackground = false, uint? Priority = null, long? PrivateRam = null, long? Commit = null);

internal sealed class ProcessMonitor(bool background = false, bool includeGpu = true, bool resources = false) : IDisposable
{
    internal readonly record struct Reading(int Id, string Name, long? Started, long? CpuTicks, long? WorkingSet,
        int? Threads, uint? BackgroundPriority = null, long? PrivateRam = null, long? Commit = null, int Parent=0);

    private readonly MachineMeter _machine = new();
    private readonly GpuMonitor? _gpu = includeGpu ? new() : null;
    private readonly object _gate = new();
    private bool _sampling, _disposed;
    private Dictionary<int, (long Started, long CpuTicks)> _previous = new();
    private long _timestamp;
    private int _processors;

    // Called by the window's background sampler. No timers or process handles survive a sample.
    internal ProcessSnapshot Sample()
    {
        using var cpuScope = DaybreakCpu.Measure(CpuArea.Diagnostics);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_sampling) throw new InvalidOperationException("A process sample is already running.");
            _sampling = true;
        }
        try
        {
            var gpu = _gpu?.Sample();
            var (cpu, memory) = _machine.SampleCpuMemory();
            var timestamp = Stopwatch.GetTimestamp();
            int processors = (int)GetActiveProcessorCount(ushort.MaxValue); // ALL_PROCESSOR_GROUPS
            var rows = Calculate(ReadProcesses(background, resources), timestamp, processors, gpu);
            return new ProcessSnapshot(rows, cpu, memory, DateTimeOffset.UtcNow, gpu?.Total);
        }
        finally
        {
            bool release;
            lock (_gate) { _sampling = false; release = _disposed; }
            if (release) _gpu?.Dispose();
        }
    }

    // Never block the UI on a pending PDH call or close its native query out from under it.
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_sampling) return;
        }
        _gpu?.Dispose();
    }

    // A single busy thread on four logical processors uses 25% of the machine.
    // Both process time and TimeSpan ticks are measured in 100-nanosecond units.
    internal IReadOnlyList<ProcessRow> Calculate(IEnumerable<Reading> readings, long timestamp, int processors,
        GpuMonitor.Result? gpu = null)
    {
        double capacity = processors > 0 && processors == _processors && timestamp > _timestamp
            ? (double)Stopwatch.GetElapsedTime(_timestamp, timestamp).Ticks * processors : 0;
        var next = new Dictionary<int, (long Started, long CpuTicks)>(_previous.Count);
        var rows = new List<ProcessRow>(_previous.Count);
        foreach (var reading in readings)
        {
            if (reading.Id <= 0) continue; // System Idle Process
            double? cpu = null;
            bool known = _previous.TryGetValue(reading.Id, out var last);
            if (reading.Started is long started && started > 0 && reading.CpuTicks is long ticks && ticks >= 0)
            {
                if (capacity > 0 && known &&
                    last.Started == started && ticks >= last.CpuTicks)
                    cpu = Math.Min(100, 100d * (ticks - last.CpuTicks) / capacity);
                next[reading.Id] = (started, ticks);
            }
            rows.Add(new ProcessRow(reading.Id, reading.Name, cpu, reading.WorkingSet, reading.Threads, reading.Started,
                known ? gpu?.ForProcess(reading.Id, reading.Started, last.Started) : null,
                IsBackground: reading.BackgroundPriority.HasValue, Priority: reading.BackgroundPriority,
                PrivateRam: reading.PrivateRam, Commit: reading.Commit));
        }
        // Drop exited or inaccessible processes. A later observation needs its own new baseline.
        _previous = next;
        _timestamp = timestamp;
        _processors = processors;
        return rows;
    }

    internal static IEnumerable<Reading> ReadProcesses(bool background, bool resources)
    {
        const uint processesOnly = 0x00000002, queryLimitedInformation = 0x1000;
        const int invalidParameter = 87, noMoreFiles = 18;
        using var snapshot = CreateToolhelp32Snapshot(processesOnly, 0);
        if (snapshot.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
        long captured = DateTime.UtcNow.ToFileTimeUtc();
        var scan = background || resources ? BackgroundApps.Capture() : null;
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        uint memorySize = (uint)Marshal.SizeOf<MemoryCounters>();
        uint extendedSize = (uint)Marshal.SizeOf<ExtendedCounters>();
        if (!Process32FirstW(snapshot, ref entry)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        do
        {
            if (entry.Id <= 0) continue;
            long? started = null, cpu = null, workingSet = null, privateRam = null, commit = null;
            // A process can disappear or deny queries. Toolhelp still supplies its name and thread count.
            using var process = OpenProcess(queryLimitedInformation, false, entry.Id);
            if (process.IsInvalid)
            {
                if (Marshal.GetLastPInvokeError() == invalidParameter) continue;
            }
            else
            {
                if (GetProcessTimes(process, out long created, out _, out long kernel, out long user))
                {
                    if (created > captured) continue; // PID reused after the Toolhelp snapshot
                    if (created > 0) started = created;
                    if (kernel >= 0 && user >= 0 && kernel <= long.MaxValue - user) cpu = kernel + user;
                }
                if (resources && ExtendedMemory(process, out var full, extendedSize) && full.Basic.Size == extendedSize)
                {
                    workingSet = (long)full.Basic.WorkingSet;
                    if (full.PrivateWorkingSet <= full.Basic.WorkingSet) privateRam = (long)full.PrivateWorkingSet;
                    commit = (long)full.PrivateUsage;
                }
                else if (K32GetProcessMemoryInfo(process, out var memory, memorySize))
                {
                    workingSet = (long)memory.WorkingSet;
                    if (resources) commit = (long)memory.PageFile;
                }
            }
            string name = Path.GetFileName(entry.Executable) ?? "";
            yield return new Reading(entry.Id, string.IsNullOrWhiteSpace(name) ? "Unknown" : name,
                started, cpu, workingSet, entry.Threads >= 0 ? entry.Threads : null,
                background || resources && ResourceAdvice.Optional(name) ? scan?.Inspect(process, entry.Id, name, started) : null,
                privateRam, commit, (int)entry.ParentId);
        } while (Process32NextW(snapshot, ref entry));
        int error = Marshal.GetLastPInvokeError();
        if (error != noMoreFiles) throw new Win32Exception(error);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage;
        public int Id;
        public nuint DefaultHeap;
        public uint Module;
        public int Threads;
        public uint ParentId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string? Executable;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCounters
    {
        public uint Size, PageFaultCount;
        public nuint PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool;
        public nuint PageFile, PeakPageFile;
    }

    // PROCESS_MEMORY_COUNTERS_EX2. Never substitute the total working set
    // for private RAM if this counter is unavailable on an older build.
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedCounters
    {
        public MemoryCounters Basic;
        public nuint PrivateUsage, PrivateWorkingSet;
        public ulong SharedCommitUsage;
    }

    [DllImport("kernel32.dll", EntryPoint="K32GetProcessMemoryInfo")]
    private static extern bool ExtendedMemory(SafeProcessHandle process, out ExtendedCounters counters, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int processId);
    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exit,
        out long kernel, out long user);
    [DllImport("kernel32.dll")]
    private static extern bool K32GetProcessMemoryInfo(SafeProcessHandle process, out MemoryCounters counters, uint size);
    [DllImport("kernel32.dll")]
    private static extern uint GetActiveProcessorCount(ushort group);
}
