using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using static Daybreak.PerformanceCounters;

namespace Daybreak;

internal sealed record MemoryBudget(long Available, long Physical, long Committed, long Limit)
{
    internal long Remaining => Math.Max(0, Limit - Committed);
    internal bool LowRam => Physical > 0 && Available <= Physical * .10;
    internal bool HighCommit => Limit > 0 && Committed >= Limit * .90;
    internal bool Critical => (Physical > 0 && Available <= Physical * .05) || (Limit > 0 && Committed >= Limit * .95);
    internal string Status => (LowRam,HighCommit) switch
    {
        (true,true) => "Low RAM and high commit",
        (true,false) => "Low available RAM",
        (false,true) => "High commit",
        _ => "Memory headroom"
    };
}
internal sealed record ResourceSample(ProcessSnapshot Snapshot, MemoryBudget? Memory,
    IReadOnlyDictionary<int, string>? Services);

// Only allocated while Task Manager's Resources tab is in use. No WMI host,
// persistent service connection, command lines, file contents or window titles.
internal sealed class ResourceProbe : IDisposable
{
    private readonly ProcessMonitor _monitor = new(includeGpu: false, resources: true);
    private QueryHandle? _query;
    private nint _ram, _commit;

    internal ResourceSample Read()
    {
        var sample = _monitor.Sample();
        // The performance provider exposes aggregate counters even for many
        // restricted processes. This fallback never authorises an action.
        if (sample.Processes.Any(p => p.PrivateRam == null))
        {
            try { sample = Supplement(sample); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or ExternalException) { }
        }
        return new(sample, Budget(), Services());
    }

    private ProcessSnapshot Supplement(ProcessSnapshot snapshot)
    {
        static Dictionary<string,long> Values(IEnumerable<GpuMonitor.Counter> data)
        {
            var result = new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in data)
                if (item.Usage >= 0 && item.Usage < long.MaxValue && !result.TryAdd(item.Instance, (long)item.Usage))
                    result[item.Instance] = -1;
            return result;
        }
        if (_query == null)
        {
            if (PdhOpenQueryW(0, 0, out _query) != 0 || _query.IsInvalid ||
                PdhAddEnglishCounterW(_query, @"\Process V2(*)\Working Set - Private", 0, out _ram) != 0 ||
                PdhAddEnglishCounterW(_query, @"\Process V2(*)\Private Bytes", 0, out _commit) != 0)
            {
                _query?.Dispose();
                _query = null;
                return snapshot;
            }
        }
        if (PdhCollectQueryData(_query) != 0 || ReadArray(_ram, Values) is not { } memory ||
            ReadArray(_commit, Values) is not { } bytes)
        {
            _query.Dispose();
            _query = null;
            return snapshot;
        }
        var rows = snapshot.Processes.ToArray();
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row.PrivateRam != null) continue;
            string name = row.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? row.Name[..^4] : row.Name;
            // Legacy Process(*) may repeat identical names in unrelated
            // orders. V2 keys include the PID, including each svchost.
            string key = FormattableString.Invariant($"{name}:{row.Id}");
            rows[i] = row with
            {
                PrivateRam = memory.TryGetValue(key, out var ws) && ws >= 0 ? ws : null,
                Commit = row.Commit ?? (bytes.TryGetValue(key, out var size) && size >= 0 ? size : null)
            };
        }
        return snapshot with { Processes = rows };
    }

    public void Dispose()
    {
        _monitor.Dispose();
        _query?.Dispose();
    }

    private static MemoryBudget? Budget()
    {
        if (!K32GetPerformanceInfo(out var p, Marshal.SizeOf<PerformanceInfo>()) ||
            p.PageSize == 0 || p.Limit == 0 || p.Physical == 0) return null;
        long Bytes(nuint pages) => checked((long)pages * (long)p.PageSize);
        return new(Bytes(p.Available), Bytes(p.Physical), Bytes(p.Committed), Bytes(p.Limit));
    }

    // Enumerate only. Windows may omit restricted services. A shared host
    // appears once with all its service names, never once per service.
    internal static Dictionary<int, string>? Services(List<ServiceRow>? inventory=null)
    {
        const int enumerate = 4, win32 = 0x30, active = 1, moreData = 234;
        const int capacity = 256 * 1024;
        var manager = OpenSCManagerW(null, null, enumerate);
        if (manager == 0) return null;
        nint buffer = 0;
        try
        {
            buffer = Marshal.AllocHGlobal(capacity);
            int cursor = 0, stride = Marshal.SizeOf<ServiceEntry>();
            var result = new Dictionary<int, string>();
            for (int page = 0; page < 16; page++)
            {
                bool complete = EnumServicesStatusExW(manager, 0, win32, inventory==null?active:3, buffer, capacity,
                    out _, out int count, ref cursor, null);
                if (!complete && (Marshal.GetLastPInvokeError() != moreData || count == 0)) return null;
                for (int i = 0; i < count; i++)
                {
                    var entry = Marshal.PtrToStructure<ServiceEntry>(buffer + i * stride);
                    inventory?.Add(new ServiceRow(Marshal.PtrToStringUni(entry.Name)??"",
                        Marshal.PtrToStringUni(entry.Display)??"",entry.State,entry.Pid));
                    if (entry.Pid <= 0 || entry.State is 1 or 2 or 3) continue;
                    string? name = Marshal.PtrToStringUni(entry.Display) ?? Marshal.PtrToStringUni(entry.Name);
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (result.TryGetValue(entry.Pid, out var others)) name = others + " · " + name;
                    result[entry.Pid] = name;
                }
                if (complete) return result;
            }
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            CloseServiceHandle(manager);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInfo
    {
        public uint Size;
        public nuint Committed, Limit, Peak, Physical, Available, Cache, Kernel, Paged, NonPaged, PageSize;
        public uint Handles, Processes, Threads;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceEntry
    {
        public nint Name, Display;
        public int Type, State, Controls, ExitCode, ServiceExit, Checkpoint, WaitHint, Pid, Flags;
    }

    [DllImport("kernel32.dll")] private static extern bool K32GetPerformanceInfo(out PerformanceInfo value, int size);
    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint OpenSCManagerW(string? machine, string? database, int access);
    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumServicesStatusExW(nint manager, int level, int types, int state, nint buffer,
        int capacity, out int needed, out int count, ref int cursor, string? group);
    [DllImport("advapi32.dll")] private static extern bool CloseServiceHandle(nint manager);
}
