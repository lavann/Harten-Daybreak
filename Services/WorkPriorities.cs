using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Daybreak;

internal sealed record WorkApp(string Name, string ImageKey)
{
    internal bool Valid => Name is { Length: > 4 and <= 260 } && Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        Name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !Name.Any(char.IsControl) &&
        ImageKey is { Length: 64 } && ImageKey.All(char.IsAsciiHexDigitUpper);

    internal bool Matches(WorkApp other) => ImageKey == other.ImageKey &&
        string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase);

    // QueryFullProcessImageName supplies an absolute Win32 image path. Neither
    // the profile nor the in-memory undo list needs to keep the path itself.
    internal static WorkApp FromImage(string image) => new(Path.GetFileName(image),
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(image.ToUpperInvariant()))));
}

internal sealed record WorkPriorityResult(int Lowered, int Skipped, int Restored, int Pending);
internal sealed record WorkProcess(int Pid, long Started, WorkApp App);
internal enum WorkPriorityChange { Rejected, Confirmed, Unconfirmed }

// One instance per session. There is no watcher, startup action or persisted
// authority to modify a future process. Each apply takes one fresh inventory.
internal sealed class WorkPriorities
{
    private const uint Normal = 0x20, BelowNormal = 0x4000;
    private readonly object _gate = new();
    private readonly HashSet<WorkProcess> _owned = [];
    private readonly IProcesses _processes;
    private bool _closing;

    internal interface IProcesses
    {
        IReadOnlyList<(WorkProcess Process, uint Priority)> Background();
        uint? Current(WorkProcess process); // 0 = exited/replaced, null = unavailable
        WorkPriorityChange Change(WorkProcess process, bool restore);
    }

    internal WorkPriorities() : this(new NativeProcesses()) { }
    internal WorkPriorities(IProcesses processes) => _processes = processes;

    internal static IReadOnlyList<WorkApp> Available() => new NativeProcesses().Background()
        .Where(row => row.Priority == Normal).Select(row => row.Process.App)
        .DistinctBy(app => app.ImageKey).OrderBy(app => app.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(app => app.ImageKey, StringComparer.Ordinal).ToArray();

    internal WorkPriorityResult Apply(IReadOnlyList<WorkApp> apps)
    {
        lock (_gate)
        {
            if (_closing || apps.Any(app => app is not { Valid: true }) ||
                apps.DistinctBy(app => app.ImageKey).Count() != apps.Count)
                return new(0, apps.Count, 0, _owned.Count);
            return Update(apps);
        }
    }

    internal WorkPriorityResult Clear()
    {
        lock (_gate) return Update([]);
    }

    // A worker queued just before exit must never lower priorities after cleanup.
    internal WorkPriorityResult Shutdown()
    {
        lock (_gate)
        {
            _closing = true;
            return Update([]);
        }
    }

    // One reviewed set of running instances. Never follow an executable name
    // to a new process, even if another copy starts during the confirmation.
    internal WorkPriorityResult Focus(IReadOnlyList<ProcessRow> approved)
    {
        lock (_gate)
        {
            if (_closing || _owned.Count > 0 || approved.Count is 0 or > 128 ||
                approved.Any(p => !ResourceAdvice.Optional(p.Name) || !p.IsBackground ||
                    p.Priority != Normal || !(p.Started > 0)) ||
                approved.DistinctBy(p => p.Id).Count() != approved.Count)
                return new(0, approved.Count, 0, _owned.Count);
            var exact = approved.ToDictionary(p => p.Id);
            return Update([], exact);
        }
    }

    private WorkPriorityResult Update(IReadOnlyList<WorkApp> apps, Dictionary<int, ProcessRow>? exact = null)
    {
        int lowered = 0, skipped = 0, restored = 0, pending = 0;
        var selected = apps.ToDictionary(app => app.ImageKey, StringComparer.Ordinal);
        var targets = new Dictionary<WorkProcess, uint>();
        if (exact != null)
        {
            foreach (var (process, priority) in _processes.Background())
                if (exact.TryGetValue(process.Pid, out var expected) && expected.Started == process.Started &&
                    process.App.Valid && process.App.Name.Equals(expected.Name, StringComparison.OrdinalIgnoreCase))
                    targets.TryAdd(process, priority);
            skipped = exact.Count - targets.Count;
        }
        else if (selected.Count > 0)
        {
            foreach (var (process, priority) in _processes.Background())
                if (selected.TryGetValue(process.App.ImageKey, out var app) && app.Matches(process.App))
                    targets.TryAdd(process, priority);
            skipped = selected.Count - targets.Keys.Select(p => p.App.ImageKey).Distinct().Count();
        }

        // Handle existing claims first. If someone changed the priority, give
        // up ownership and do not immediately reapply it in this same switch.
        foreach (var owned in _owned.ToArray())
        {
            bool retain = targets.Remove(owned, out uint seen);
            if (retain && seen != BelowNormal)
            {
                _owned.Remove(owned);
                skipped++;
                continue;
            }
            uint? current = _processes.Current(owned);
            if (current == null) { pending++; continue; }
            if (current != BelowNormal)
            {
                _owned.Remove(owned);
                if (current != 0) skipped++;
                continue;
            }
            if (retain) continue;
            if (_processes.Change(owned, restore: true) != WorkPriorityChange.Confirmed)
            {
                pending++;
                continue;
            }
            _owned.Remove(owned);
            restored++;
        }

        foreach (var (process, priority) in targets)
        {
            if (priority != Normal) { skipped++; continue; }
            var result = _processes.Change(process, restore: false);
            if (result == WorkPriorityChange.Rejected) { skipped++; continue; }
            // A successful write followed by a failed read still needs cleanup.
            _owned.Add(process);
            if (result == WorkPriorityChange.Confirmed) lowered++;
            else pending++;
        }
        return new(lowered, skipped, restored, pending);
    }

    private sealed class NativeProcesses : IProcesses
    {
        private const uint QueryLimited = 0x1000, Synchronize = 0x100000, WaitTimeout = 258;
        private const int InvalidParameter = 87;

        public IReadOnlyList<(WorkProcess Process, uint Priority)> Background()
        {
            var rows = new List<(WorkProcess, uint)>();
            if (BackgroundApps.Capture() is not { } scan) return rows;
            var ids = new int[1024];
            while (true)
            {
                int capacity = ids.Length * sizeof(int);
                if (!K32EnumProcesses(ids, capacity, out int bytes)) return rows;
                if (bytes == capacity)
                {
                    if (ids.Length >= 65536) return rows;
                    ids = new int[ids.Length * 2];
                    continue;
                }
                var image = new StringBuilder(1024);
                foreach (int pid in ids.AsSpan(0, bytes / sizeof(int)))
                {
                    if (pid <= 4 || pid == Environment.ProcessId) continue;
                    using var handle = OpenProcess(QueryLimited, false, pid);
                    if (handle.IsInvalid || !GetProcessTimes(handle, out long started, out _, out _, out _)) continue;
                    int size = image.Capacity;
                    if (!QueryFullProcessImageNameW(handle, 0, image.Clear(), ref size)) continue;
                    string path = image.ToString();
                    string name = Path.GetFileName(path);
                    if (scan.Inspect(handle, pid, name, started) is uint priority)
                        rows.Add((new WorkProcess(pid, started, WorkApp.FromImage(path)), priority));
                }
                return rows;
            }
        }

        public uint? Current(WorkProcess expected)
        {
            using var handle = OpenProcess(QueryLimited | Synchronize, false, expected.Pid);
            if (handle.IsInvalid) return Marshal.GetLastPInvokeError() == InvalidParameter ? 0u : null;
            uint wait = WaitForSingleObject(handle, 0);
            if (wait == 0) return 0;
            if (wait != WaitTimeout || !GetProcessTimes(handle, out long started, out _, out _, out _)) return null;
            if (started != expected.Started) return 0;
            var image = new StringBuilder(1024);
            int length = image.Capacity;
            if (!QueryFullProcessImageNameW(handle, 0, image, ref length)) return null;
            if (!expected.App.Matches(WorkApp.FromImage(image.ToString()))) return 0;
            uint priority = GetPriorityClass(handle);
            return priority == 0 ? null : priority;
        }

        public WorkPriorityChange Change(WorkProcess process, bool restore)
        {
            try { return ProcessActions.ChangeWorkPriority(process, restore); }
            catch (Exception e) when (e is Win32Exception or IOException or ArgumentException or InvalidOperationException or
                UnauthorizedAccessException or System.Security.SecurityException or ExternalException or NotSupportedException)
            { return WorkPriorityChange.Rejected; }
        }

        [DllImport("kernel32.dll")] private static extern bool K32EnumProcesses([Out] int[] ids, int capacity, out int bytes);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle process,
            out long created, out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll")] private static extern uint GetPriorityClass(SafeProcessHandle process);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle process, uint timeout);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder image, ref int size);
    }
}
