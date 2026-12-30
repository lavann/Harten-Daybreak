using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Daybreak;

// Dispatcher-owned. Only inspect this process, on demand. Never persist names,
// addresses or handles. Missing evidence stays in the process remainder.
internal sealed class CpuThreads
{
    private readonly record struct Entry(long Created, CpuArea Area, CpuUse Baseline);
    private readonly Dictionary<int, Entry> _entries = new();
    private readonly long _since;
    private long? _lastScan;

    internal CpuThreads(bool reset)
    {
        if (!reset) return;
        _since = DateTime.UtcNow.ToFileTimeUtc();
        Discover(baseline: true);
    }

    internal static CpuArea? Classify(bool graphics, string? name) => graphics ? CpuArea.Graphics : name switch
    {
        "Daybreak desktop shortcuts" => CpuArea.Shortcuts,
        ".NET Finalizer" or ".NET TP Gate" or ".NET Tiered Compilation Worker" or
        ".NET Server GC" or ".NET BGC" or ".NET Background GC" => CpuArea.Runtime,
        // Pool workers, timers and the notification area may already have
        // measured sections. Never add their entire thread to the total.
        _ => null
    };

    internal Dictionary<CpuArea, CpuUse> Read()
    {
        if (!_lastScan.HasValue || Environment.TickCount64 - _lastScan >= 30000)
            Discover(baseline: false);
        var result = new Dictionary<CpuArea, CpuUse>();
        foreach (var (id, entry) in _entries)
        {
            using var handle = OpenThread(0x800, false, id);
            if (handle.IsInvalid || GetProcessIdOfThread(handle) != Environment.ProcessId ||
                !Reading(handle, out var created, out var now) || created != entry.Created ||
                now.Since(entry.Baseline) is not { } delta) continue;
            result[entry.Area] = CpuUse.Plus(result.GetValueOrDefault(entry.Area), delta);
        }
        return result;
    }

    private void Discover(bool baseline)
    {
        _lastScan = Environment.TickCount64;
        try
        {
            using var app = Process.GetCurrentProcess();
            var live = new HashSet<int>();
            int ui = GetCurrentThreadId();
            nint graphics = GetModuleHandleW("wpfgfx_cor3.dll");
            foreach (ProcessThread thread in app.Threads)
            {
                int id = thread.Id;
                if (id == ui || live.Count >= 32) continue;
                using var handle = OpenThread(0x800, false, id);
                if (handle.IsInvalid || GetProcessIdOfThread(handle) != Environment.ProcessId ||
                    !Reading(handle, out var created, out var now)) continue;
                if (_entries.TryGetValue(id, out var existing) && existing.Created == created)
                {
                    live.Add(id);
                    continue;
                }
                if (!baseline && created < _since) continue;
                string? name = Description(handle);
                var area = Classify(string.IsNullOrEmpty(name) && IsGraphics(id, graphics), name);
                if (area == null) continue;
                _entries[id] = new(created, area.Value, baseline ? now : default);
                live.Add(id);
            }
            // Terminated threads' time remains in the process total.
            foreach (int id in new List<int>(_entries.Keys))
                if (!live.Contains(id)) _entries.Remove(id);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException
            or EntryPointNotFoundException or UnauthorizedAccessException) { }
    }

    private static bool Reading(SafeWaitHandle h, out long created, out CpuUse use)
    {
        use = default;
        if (!GetThreadTimes(h, out created, out _, out long kernel, out long user) ||
            !QueryThreadCycleTime(h, out ulong cycles)) return false;
        use = new(kernel + user, cycles);
        return true;
    }

    private static string? Description(SafeWaitHandle h)
    {
        if (GetThreadDescription(h, out nint text) < 0 || text == 0) return null;
        try { return Marshal.PtrToStringUni(text); }
        finally { LocalFree(text); }
    }

    // Windows exposes the original entry point only through an optional
    // dynamic query. Attribute graphics only when the owning module matches.
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int QueryStart(SafeWaitHandle h, int kind, out nint address, int bytes, out int returned);
    private static readonly QueryStart? Query = Resolve();

    private static QueryStart? Resolve()
    {
        var module = GetModuleHandleW("ntdll.dll");
        return module != 0 && NativeLibrary.TryGetExport(module, "NtQueryInformationThread", out var fn)
            ? Marshal.GetDelegateForFunctionPointer<QueryStart>(fn) : null;
    }

    private static bool IsGraphics(int id, nint module)
    {
        if (module == 0 || Query == null) return false;
        using var h = OpenThread(0x40, false, id);
        return !h.IsInvalid && GetProcessIdOfThread(h) == Environment.ProcessId &&
            Query(h, 9, out var address, IntPtr.Size, out int size) == 0 && size == IntPtr.Size && address != 0 &&
            GetModuleHandleExW(0x6, address, out nint owner) && owner == module;
    }

    [DllImport("kernel32.dll")] private static extern SafeWaitHandle OpenThread(int access, bool inherit, int id);
    [DllImport("kernel32.dll")] private static extern int GetProcessIdOfThread(SafeWaitHandle h);
    [DllImport("kernel32.dll")] private static extern int GetCurrentThreadId();
    [DllImport("kernel32.dll")] private static extern int GetThreadDescription(SafeWaitHandle h, out nint text);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint text);
    [DllImport("kernel32.dll")] private static extern bool GetThreadTimes(SafeWaitHandle h,out long created,out long end,out long kernel,out long user);
    [DllImport("kernel32.dll")] private static extern bool QueryThreadCycleTime(SafeWaitHandle h,out ulong cycles);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)] private static extern nint GetModuleHandleW(string name);
    [DllImport("kernel32.dll")] private static extern bool GetModuleHandleExW(int flags, nint address, out nint owner);
}
