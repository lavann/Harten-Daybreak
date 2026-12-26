using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Daybreak;

// The supervisor and shell hold the only job handles. Neither process is
// a member. The job owns only applications started for this temporary trial.
internal sealed class TrialJob : IDisposable
{
    private const int BasicAccounting = 1, ExtendedLimits = 9;
    private const uint KillOnClose = 0x2000, Assign = 1, Query = 4;
    private const uint ExtendedStartup = 0x80000;
    private const nuint JobList = 0x2000D; // PROC_THREAD_ATTRIBUTE_JOB_LIST
    private readonly JobHandle _job;
    private readonly string _desktop;
    private readonly bool _owner;

    private TrialJob(JobHandle job, string id, bool owner)
    {
        _job = job;
        _desktop = ShellTrial.DesktopName(id);
        _owner = owner;
    }

    private static string Name(string id) => Guid.TryParseExact(id, "N", out _)
        ? $@"Local\Harten.Daybreak.{id}.apps"
        : throw new ArgumentException("Invalid trial identifier.", nameof(id));

    internal static TrialJob Create(string id)
    {
        var job = CreateJobObjectW(0, Name(id));
        int error = Marshal.GetLastPInvokeError();
        try
        {
            if (job.IsInvalid || error == 183) throw new Win32Exception(error); // ERROR_ALREADY_EXISTS
            var limits = new Limits { Flags = KillOnClose };
            if (!SetInformationJobObject(job, ExtendedLimits, ref limits, Marshal.SizeOf<Limits>()))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            return new TrialJob(job, id, true);
        }
        catch { job.Dispose(); throw; }
    }

    internal static TrialJob Open(string id)
    {
        var job = OpenJobObjectW(Assign | Query, false, Name(id));
        try
        {
            if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
            if (!ReadLimits(job, ExtendedLimits, out var limits, Marshal.SizeOf<Limits>(), 0))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            if (limits.Flags != KillOnClose)
                throw new InvalidOperationException("Unexpected trial application limits.");
            return new TrialJob(job, id, false);
        }
        catch { job.Dispose(); throw; }
    }

    private Accounting Counts
    {
        get
        {
            if (!QueryInformationJobObject(_job, BasicAccounting, out var info, Marshal.SizeOf<Accounting>(), 0))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            return info;
        }
    }

    internal int ActiveCount => Counts.ActiveProcesses;
    internal int Launched => Counts.TotalProcesses;

    internal bool Contains(Process process)
    {
        try
        {
            return !process.HasExited && IsProcessInJob(process.SafeHandle, _job, out bool member) && member;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { return false; }
    }

    // Only the supervisor may drain, after the worker can no longer launch.
    // Termination can be asynchronous, so check the kernel's member count.
    internal bool Drain(int timeoutMs)
    {
        if (!_owner || timeoutMs < 0) return false;
        try
        {
            if (ActiveCount == 0) return true;
            if (!TerminateJobObject(_job, 1)) return false;
            var elapsed = Stopwatch.StartNew();
            while (ActiveCount != 0)
            {
                if (elapsed.ElapsedMilliseconds >= timeoutMs) return false;
                Thread.Sleep(25);
            }
            return true;
        }
        catch (Win32Exception) { return false; }
    }

    internal Process Start(string desktopName, TrialApp app)
    {
        if (_owner || desktopName != _desktop || !TrialDesktop.On(_desktop) || !TrialDesktop.Active(_desktop))
            throw new InvalidOperationException("The trial desktop is not active.");
        if (app.Key is not ("charmap" or "winver" or "notepad"))
            throw new InvalidOperationException("Unknown trial application.");
        string path = Path.Combine(Environment.SystemDirectory, app.Key + ".exe");
        if (!string.Equals(app.Path, path, StringComparison.OrdinalIgnoreCase) || !Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("Unexpected trial application path.");

        var info = Launch(path);
        Process? process = null;
        try
        {
            process = Process.GetProcessById(info.Pid);
            var image = new StringBuilder(512);
            int length = image.Capacity;
            if (!CompareObjectHandles(info.Process, process.SafeHandle) || !Contains(process) ||
                !QueryFullProcessImageNameW(process.SafeHandle, 0, image, ref length) ||
                !string.Equals(path, image.ToString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Windows could not verify the trial application.");
            return process;
        }
        catch
        {
            // Only the exact handle returned by this CreateProcess call.
            TerminateProcess(info.Process, 1);
            process?.Dispose();
            throw;
        }
        finally { CloseHandle(info.Thread); CloseHandle(info.Process); }
    }

    private Created Launch(string path)
    {
        // Assign at creation, so even a worker crash between native calls
        // cannot leave an untracked process on the temporary desktop.
        nuint bytes = 0;
        InitializeProcThreadAttributeList(0, 1, 0, ref bytes);
        if (bytes == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        nint buffer = Marshal.AllocHGlobal(checked((nint)bytes + IntPtr.Size));
        bool initialized = false, pinned = false;
        try
        {
            nint member = buffer + (nint)bytes;
            if (!InitializeProcThreadAttributeList(buffer, 1, 0, ref bytes))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            initialized = true;
            _job.DangerousAddRef(ref pinned);
            Marshal.WriteIntPtr(member, _job.DangerousGetHandle());
            if (!UpdateProcThreadAttribute(buffer, 0, JobList, member, (nuint)IntPtr.Size, 0, 0))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            var startup = new StartupEx
            {
                Size = Marshal.SizeOf<StartupEx>(), DesktopName = @"WinSta0\" + _desktop, Attributes = buffer
            };
            var command = new StringBuilder($"\"{path}\"");
            if (!CreateProcessW(path, command, 0, 0, false, ExtendedStartup, 0, Environment.SystemDirectory,
                    ref startup, out var info))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            return info;
        }
        finally
        {
            if (initialized) DeleteProcThreadAttributeList(buffer);
            if (pinned) _job.DangerousRelease();
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose() => _job.Dispose();

    private sealed class JobHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public JobHandle() : base(true) { }
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Limits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinSet, MaxSet;
        public uint ActiveLimit;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong Reads, Writes, Other, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Accounting
    {
        public long UserTime, KernelTime, PeriodUserTime, PeriodKernelTime;
        public int PageFaults, TotalProcesses, ActiveProcesses, Terminated;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupEx
    {
        public int Size;
        public nint Reserved;
        public string DesktopName;
        public nint Title;
        public int X, Y, XSize, YSize, XCount, YCount, Fill, Flags;
        public ushort Show, ReservedLength;
        public nint ReservedBytes, In, Out, Error, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Created
    {
        public nint Process, Thread;
        public int Pid, Tid;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern JobHandle CreateJobObjectW(nint security, string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern JobHandle OpenJobObjectW(uint access, bool inherit, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(JobHandle job, int kind, ref Limits limits, int size);
    [DllImport("kernel32.dll", EntryPoint = "QueryInformationJobObject", SetLastError = true)]
    private static extern bool ReadLimits(JobHandle job, int kind, out Limits limits, int size, nint written);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(JobHandle job, int kind, out Accounting data, int size, nint written);
    [DllImport("kernel32.dll")] private static extern bool IsProcessInJob(SafeProcessHandle process, JobHandle job, out bool member);
    [DllImport("kernel32.dll")] private static extern bool TerminateJobObject(JobHandle job, uint code);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(nint process, uint code);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, uint flags, ref nuint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(nint list, uint flags, nuint attribute, nint value,
        nuint size, nint previous, nint returned);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateProcessW(string application, StringBuilder command, nint processSecurity,
        nint threadSecurity, bool inherit, uint flags, nint environment, string directory,
        ref StartupEx startup, out Created created);
    [DllImport("kernelbase.dll")] private static extern bool CompareObjectHandles(nint first, SafeProcessHandle second);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
}
