using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Daybreak;

// The UI never hides Explorer. A child process checks its parent, claims
// the emergency shortcut, changes auto-hide if needed, then hides the bars.
// A dead UI therefore cannot prevent the child from restoring Explorer.
internal sealed class TaskbarGuard : IDisposable
{
    private const string Switch = "--taskbar-guard";
    private const string Marker = "taskbar-guard.pending";
    private const string Failed = "Daybreak couldn’t start taskbar recovery. Windows keeps its taskbar.";
    private const string RecoveryError = "Check the Windows taskbar and its auto-hide setting. Daybreak couldn’t verify recovery.";
    private readonly TaskbarGuardLink _link;
    private readonly Process _child;
    private readonly string _id;
    private volatile bool _disposed;
    private bool _simulated;
    private string? _result;
    private IDisposable? _profile;
    internal bool Native { get; private set; }

    private TaskbarGuard(TaskbarGuardLink link, Process child, string id) => (_link, _child, _id) = (link, child, id);

    private static bool Hosted => Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted" &&
        Environment.GetEnvironmentVariable("RUNNER_OS") == "Windows";
    private static string Folder => Hosted ? Path.Combine(Path.GetTempPath(), "Daybreak-Guard-VM") : Profile.Folder;
    private static string FileName => Path.Combine(Folder, Marker);
    internal static bool RecoveryPending => File.Exists(FileName);

    // The pending marker prevents silently enabling the replacement again
    // after an unclean exit, even if auto-hide already belonged to Windows.
    private static string? Owner()
    {
        var file = new FileInfo(FileName);
        if (!file.Exists || file.Length != 32 || (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
        string id = File.ReadAllText(file.FullName);
        return Guid.TryParseExact(id, "N", out _) ? id : null;
    }

    internal static bool AcknowledgeRecovery() => Forget(null);
    private static bool Forget(string? expected)
    {
        try
        {
            if (!RecoveryPending) return true;
            if (Owner() is not { } id || (expected != null && expected != id)) return false;
            File.Delete(FileName);
            return true;
        }
        catch (Exception ex) when (Recoverable(ex)) { return false; }
    }

    private static bool Recoverable(Exception ex) => ex is IOException or UnauthorizedAccessException or
        InvalidOperationException or Win32Exception or ArgumentException or WaitHandleCannotBeOpenedException or
        NotSupportedException or System.Security.SecurityException;

    internal int ProcessId => _child.Id;
    internal bool Exited
    {
        get
        {
            try { return _disposed || _child.HasExited; }
            catch (InvalidOperationException) { return true; }
        }
    }
    internal bool Releasing
    {
        get
        {
            try { return Exited || _link.State >= TaskbarGuardLink.Releasing; }
            catch (ObjectDisposedException) { return true; }
        }
    }

    internal static TaskbarGuard? Start(nint[] bars, out string? error, bool managedReference=false)
    {
        error = Failed;
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not { } exe ||
            Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) ||
            !TaskbarGuardLink.ValidBars(bars)) return null;
        if (RecoveryPending)
        {
            error = "The previous Daybreak session ended unexpectedly. Check the Windows taskbar before trying again.";
            return null;
        }

        string id = Guid.NewGuid().ToString("N");
        TaskbarGuardLink? link = null;
        TaskbarGuard? guard = null;
        try
        {
            Directory.CreateDirectory(Folder);
            using (var marker = new FileStream(FileName, FileMode.CreateNew, FileAccess.Write))
            {
                marker.Write(System.Text.Encoding.ASCII.GetBytes(id));
                marker.Flush(true);
            }
            link = new TaskbarGuardLink(id, true);
            link.Publish(bars);
            FileStream? image=null;
            if (!managedReference || !Hosted)
            {
                try { image=TaskbarGuardNative.Open(exe, Folder); }
                catch (Exception ex) when (Recoverable(ex)) { }
            }
            using var held=image;
            var info = new ProcessStartInfo(image?.Name ?? exe)
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetDirectoryName(image?.Name ?? exe)!,
                ArgumentList = { Switch, id, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) }
            };
            Process child;
            bool native=image!=null;
            try { child=Process.Start(info) ?? throw new InvalidOperationException(); }
            catch (Win32Exception) when (native)
            {
                // Only fall back if no child was created. Never run two guards.
                info.FileName=exe;
                info.WorkingDirectory=Path.GetDirectoryName(exe)!;
                child=Process.Start(info) ?? throw new InvalidOperationException();
                native=false;
            }
            guard = new TaskbarGuard(link, child, id) { Native=native };
            link.ChildId = child.Id;
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 5000 && !child.WaitForExit(30))
            {
                TaskbarGuardWindows.ServiceRequests();
                if (link.State != TaskbarGuardLink.Ready) continue;
                link.Heartbeat = TaskbarGuardLink.Now;
                guard._profile = DaybreakMemory.Attach(child, native ? "Rust taskbar guard" : "Managed taskbar guard");
                error = null;
                return guard;
            }
            if (child.HasExited) error = child.ExitCode switch
            {
                21 => "Ctrl+Alt+Shift+F11 is in use. Free the recovery shortcut before switching to Daybreak only.",
                22 => "Daybreak needs a visible Windows taskbar and an active Daybreak bar on the primary display.",
                23 => "Windows couldn’t confirm auto-hide. Check the taskbar position and preferences.",
                24 => "Windows couldn’t hide its taskbar reliably. Daybreak returned to Companion mode.",
                _ => Failed
            };
        }
        catch (Exception ex) when (Recoverable(ex)) { error = Failed; }
        if (guard != null) error = guard.Stop() ?? error;
        else { link?.Dispose(); Forget(id); }
        return null;
    }

    // Called by the dispatcher, never a worker thread. An unresponsive UI
    // must stop producing heartbeats even if its process is still alive.
    internal bool Pulse(nint[] bars) => !Releasing && !_simulated && _link.Publish(bars);

    internal void SimulateDisconnect()
    {
        if (!Hosted) throw new InvalidOperationException("The guard exercise requires the hosted VM.");
        _simulated = true;
        _link.Heartbeat = 0;
    }

    internal string? Stop()
    {
        if (_disposed) return _result;
        try
        {
            _link.Stop = true;
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 3500 && !_child.WaitForExit(30))
                TaskbarGuardWindows.ServiceRequests();
            bool ended = _child.HasExited;
            if (!ended || _link.State != TaskbarGuardLink.Restored)
            {
                // If the helper itself crashed the UI can still release its
                // exact Explorer windows and reverse only its own preference.
                bool shown = new TaskbarGuardWindows(_link, Environment.ProcessId).Restore();
                var session = new TaskbarSession(new WindowsTaskbar(), Folder);
                if (!ended || !shown || (_link.Managed && session.RecoveryPending &&
                    session.Recover(() => true) != null)) _result = RecoveryError;
            }
            if (_result == null && !Forget(_id)) _result = RecoveryError;
        }
        catch (Exception ex) when (Recoverable(ex)) { _result = RecoveryError; }
        finally
        {
            _disposed = true;
            _profile?.Dispose();
            _child.Dispose();
            _link.Dispose();
        }
        return _result;
    }

    public void Dispose() => Stop();

    internal static int Run(string[] args)
    {
        if (args is not [Switch, var id, var parent] || !Guid.TryParseExact(id, "N", out _) ||
            !int.TryParse(parent, out int pid) || pid <= 0 || pid == Environment.ProcessId) return 20;
        try
        {
            using var owner = Process.GetProcessById(pid);
            using var self = Process.GetCurrentProcess();
            _ = owner.SafeHandle;
            if (!TaskbarGuardWindows.IsParent(pid) || self.SessionId == 0 || self.SessionId != owner.SessionId || owner.StartTime > self.StartTime ||
                !string.Equals(owner.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) ||
                Owner() != id) return 20;
            using var link = new TaskbarGuardLink(id, false);
            for (int i = 0; i < 50 && link.ChildId == 0; i++) Thread.Sleep(10);
            if (link.ChildId != Environment.ProcessId || link.Stop || owner.HasExited || Expired(link)) return 20;
            var bars = new TaskbarGuardWindows(link, pid);
            if (!bars.Available()) return 22;
            var windows = new WindowsTaskbar();
            var session = new TaskbarSession(windows, Folder);
            if (!TaskbarGuardWindows.Arm()) return 21;
            try
            {
                link.Managed = windows.ReadAutoHide() == false && !session.RecoveryPending;
                if (session.Enable() != null) return 23;
                if (link.Stop || owner.HasExited || Expired(link)) return 20;
                if (!bars.Reconcile()) return 24;
                link.State = TaskbarGuardLink.Ready;
                while (!link.Stop && !owner.WaitForExit(120))
                {
                    if (Expired(link) || TaskbarGuardWindows.Emergency()) break;
                    if (!bars.Reconcile()) return 24;
                }
                return 0;
            }
            finally
            {
                link.State = TaskbarGuardLink.Releasing;
                TaskbarGuardWindows.Disarm();
                // Restore the visible surfaces first. Let the separate tray
                // thread release its own HWND before querying Explorer.
                bool shown = bars.Restore();
                for (int i = 0; i < 30 && bars.TrayStillAttached(); i++) Thread.Sleep(50);
                if (session.Release() == null && shown) link.State = TaskbarGuardLink.Restored;
                if (owner.HasExited && !bars.TrayStillAttached()) TaskbarGuardWindows.NotifyClients();
            }
        }
        catch (Exception ex) when (Recoverable(ex)) { return 25; }
    }

    private static bool Expired(TaskbarGuardLink link)
    {
        long beat = link.Heartbeat;
        return TaskbarGuardLink.TimedOut(TaskbarGuardLink.Now, beat);
    }
}
