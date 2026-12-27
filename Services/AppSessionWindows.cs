using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Daybreak;

internal static class AppSessionWindows
{
    private static readonly SemaphoreSlim RestoreGate = new(1, 1);
    private static readonly ConditionalWeakTable<WorkspaceWindow, ExitProbe> Probes = new();

    internal static Task<AppSession> CaptureAsync(CancellationToken token, AppSession? previous = null) =>
        Task.Run(async () =>
        {
            var windows = WorkspaceWindows.CaptureForSwitching(privacy: false)
                .Where(w => AppSession.Supported(w.Info) && WorkspaceWindows.CanArrange(w))
                .Take(AppSession.Limit).ToArray();
            if (windows.Length == 0) return AppSession.Empty;
            await AppCatalog.GetAsync(token).ConfigureAwait(false);
            var chrome = windows.Any(w => w.Info.App == ChromeProfiles.Browser)
                ? ChromeProfiles.Discover(AppCatalog.ChromeModels()) : null;
            var prior = previous is { Valid: true } ? previous : AppSession.Empty;
            var bySession = prior.Windows.ToDictionary(w => w.SessionKey);
            var launchers = new Dictionary<string,TaskbarPin>();
            foreach (var group in windows.GroupBy(w => w.Info.AppKey))
            {
                token.ThrowIfCancellationRequested();
                var window = group.First();
                // Never bind one launcher to two images claiming the same identity.
                if (group.Any(w => w.Info.App != window.Info.App ||
                    !string.Equals(w.ImagePath, window.ImagePath, StringComparison.OrdinalIgnoreCase))) continue;
                var old = prior.Launchers.FirstOrDefault(p => p.Key == group.Key);
                try
                {
                    if (CaptureLauncher(window, chrome?.ContainsKey(group.Key) == true,
                        bySession.ContainsKey(window.Info.SessionKey) ? old : null) is { Valid: true } launcher)
                        launchers.Add(launcher.Key, launcher);
                }
                catch (Exception ex) when (Unavailable(ex)) { /* Preserve the layout. */ }
            }
            var rows = new List<WorkspaceWindow>();
            var processes = new Dictionary<uint,ExitProbe>();
            foreach (var window in windows)
            {
                token.ThrowIfCancellationRequested();
                string key = window.Info.AppKey;
                var row = window.Info with { CatalogId = launchers.GetValueOrDefault(key)?.CatalogId };
                rows.Add(row);
                if (bySession.TryGetValue(row.SessionKey, out var old) && Probes.TryGetValue(old,out var existing))
                    Probes.Add(row,existing);
                else if (window.ProcessStarted is long start)
                {
                    if (!processes.TryGetValue(window.ProcessId, out var probe))
                        processes[window.ProcessId] = probe = new ExitProbe(window.ProcessId,start);
                    Probes.Add(row,probe);
                }
            }
            return new AppSession(rows.ToArray(), launchers.Values.ToArray());
        }, token);

    private static TaskbarPin? CaptureLauncher(LiveWindow window, bool knownChrome, TaskbarPin? previous)
    {
        string key = window.Info.AppKey, name = window.Info.App;
        if (window.ImagePath is not string path) return null;
        if (name == ChromeProfiles.Browser)
            return knownChrome && Path.GetFileName(path).Equals("chrome.exe", StringComparison.OrdinalIgnoreCase)
                ? new(key,name,ChromeProfile:true) : null;
        if (AppCatalog.ForWindow(key) is { } app) return new(key,name,app.Id);
        // Only an unambiguous, directly identified Win32 installation can
        // use this fallback. Never run an app host on behalf of its child.
        if (!AppSession.Ordinary(path) || AppSession.ImageKey(path) != key || !InstalledPath(path)) return null;
        // Reuse the original fingerprint while this exact window is alive.
        // An in-place software update must not silently bless the new image.
        if (previous?.Executable == path) return previous;
        using var file = TaskbarPin.OpenImage(path);
        return file is { Length: > 0 and <= 512L*1024*1024 }
            ? new(key,name,Executable:path,Fingerprint:TaskbarPin.Hash(file)) : null;
    }

    private static bool InstalledPath(string path)
    {
        // The classic system editor is also a direct, no-argument launch.
        if (string.Equals(path, Path.Combine(Environment.SystemDirectory, "notepad.exe"),
            StringComparison.OrdinalIgnoreCase)) return true;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        foreach (var folder in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Path.Combine(local,"Programs") })
            if (Path.IsPathFullyQualified(folder) && path.StartsWith(folder + "\\",StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    internal static Task<AppSessionItem[]> MissingAsync(AppSession session, CancellationToken token) =>
        Task.Run(() => session.Missing(WorkspaceWindows.Capture().Select(w => w.Info)), token);

    internal static Task<RestoreResult> RestoreAsync(AppSession session, bool reopen, CancellationToken token,
        bool automatic = false) => Restore(session, reopen, token, automatic, null);

    private static async Task<RestoreResult> Restore(AppSession session, bool reopen, CancellationToken token,
        bool automatic, Action<Process>? observe)
    {
        if (session is not { Valid:true }) throw new InvalidDataException("Invalid saved app session.");
        if (session.Count == 0) return new(0,0,0,0,0);
        if (!await RestoreGate.WaitAsync(0, token)) throw new InvalidOperationException("A restore is already in progress.");
        try
        {
            if (reopen && session.Launchers.Length > 0)
                await Prepare(session,automatic,token,observe);
            token.ThrowIfCancellationRequested();
            // Reuse the same exact-window verification, monitor scaling and
            // Undo journal as ordinary workspaces. Prepare owns all launches.
            return await WorkspaceRestore.Restore(new Workspace(Guid.NewGuid().ToString("D"),"Session",
                DateTimeOffset.UtcNow,session.Windows),token);
        }
        finally { RestoreGate.Release(); }
    }

    private static async Task Prepare(AppSession session,bool automatic,CancellationToken token,Action<Process>? observe)
    {
        await AppCatalog.GetAsync(token,refresh:true);
        static bool Open(string key) => WorkspaceWindows.Capture().Any(w => w.Info.AppKey == key);
        var running = WorkspaceWindows.Capture().Select(w => w.Info);
        var pending = new HashSet<string>();
        foreach (var pin in session.MissingLaunchers(running, automatic))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (pin.Executable is { } path)
                {
                    if (automatic || !InstalledPath(path)) continue;
                    using var image = await Task.Run(() => Verify(pin),token);
                    token.ThrowIfCancellationRequested();
                    if (image == null || Open(pin.Key)) continue;
                    using var launched = Process.Start(new ProcessStartInfo(path)
                        { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! });
                    if (launched != null)
                    {
                        observe?.Invoke(launched);
                        pending.Add(pin.Key);
                    }
                }
                else if (!Open(pin.Key) && (pin.ChromeProfile
                    ? ChromeProfiles.Open(pin.Key,AppCatalog.ChromeModels())
                    : AppCatalog.ForWindow(pin.Key) is { } registered &&
                        registered.Id == pin.CatalogId && AppCatalog.Launch(registered)))
                    pending.Add(pin.Key);
            }
            catch (Exception ex) when (Unavailable(ex)) { /* Restore other apps and report missing windows. */ }
        }
        // The process may have handed off to another process. Wait for
        // windows, never count a successful launch as a confirmed restore.
        var previous = new HashSet<string>();
        for (int i = 0; i < 48 && pending.Count > 0; i++)
        {
            await Task.Delay(250,token);
            var live = WorkspaceWindows.Capture();
            foreach (var w in live)
                if (previous.Contains(w.Info.SessionKey)) pending.Remove(w.Info.AppKey);
            previous = live.Select(w => w.Info.SessionKey).ToHashSet();
        }
    }

    private static FileStream? Verify(TaskbarPin pin)
    {
        var image = TaskbarPin.OpenImage(pin.Executable!);
        if (image == null) return null;
        try
        {
            if (image.Length is > 0 and <= 512L*1024*1024 && TaskbarPin.Hash(image) == pin.Fingerprint)
                return image;
        }
        catch { image.Dispose(); throw; }
        image.Dispose();
        return null;
    }

    private static bool Unavailable(Exception e) => e is IOException or UnauthorizedAccessException or
        InvalidOperationException or NotSupportedException or ArgumentException or Win32Exception or
        ExternalException or System.Security.SecurityException;

    // Only the disposable release runner can enter this fixture. Retain
    // process objects for our own two empty editors, never close by name.
    internal static async Task ExerciseAsync()
    {
        static bool Safe() => ShellTrial.Hosted && TrialDesktop.On(TrialDesktop.Home) &&
            TrialDesktop.Active(TrialDesktop.Home);
        if (!Safe()) throw new InvalidOperationException("Hosted desktop required.");
        string image = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        string key = AppSession.ImageKey(image);
        if (WorkspaceWindows.CaptureForSwitching(true).Any(w => w.Info.AppKey == key))
            throw new InvalidOperationException("Session fixture requires an unused editor.");
        static async Task CloseEditor(Process process)
        {
            if (process.HasExited) return;
            process.Refresh();
            if (Safe() && !process.HasExited) process.CloseMainWindow();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        var token = timeout.Token;
        AppSession saved;
        using (var original = Process.Start(new ProcessStartInfo(image) { UseShellExecute=false })
            ?? throw new InvalidOperationException("No empty session editor."))
        {
            try
            {
                LiveWindow? row = null;
                for (int i=0; i<60 && row == null; i++)
                {
                    await Task.Delay(60,token);
                    row = WorkspaceWindows.CaptureForSwitching(true).FirstOrDefault(w => w.ProcessId == original.Id &&
                        w.Info.AppKey == key && WorkspaceWindows.CanArrange(w));
                }
                if (!Safe() || row == null) throw new InvalidOperationException("No classic editor for session check.");
                // Capture only the runner's own verified blank window.
                var launcher = CaptureLauncher(row,false,null);
                if (launcher?.Executable == null) throw new InvalidOperationException("Missing direct editor identity.");
                var area = row.Info.Area;
                var target = new WorkspaceBounds(area.Left + area.Width/8,area.Top + area.Height/8,
                    area.Width*3/4,area.Height*3/4);
                saved = new([row.Info with { Bounds=target,State="Normal" }],[launcher]);
            }
            finally { await CloseEditor(original); }
        }
        if (!Safe() || (await MissingAsync(saved,token)).Length != 1)
            throw new InvalidOperationException("Original editor is still open.");
        var created = new List<Process>();
        try
        {
            for (int i=0; i<2; i++)
            {
                var result = await Restore(saved,true,token,false, process =>
                    created.Add(Process.GetProcessById(process.Id)));
                if (!Safe() || result.Restored != 1 || created.Count != 1 || created[0].HasExited ||
                    !WorkspaceWindows.CaptureForSwitching(true).Any(w => w.ProcessId == created[0].Id &&
                        w.Info.AppKey == key && WorkspaceRestore.AtTarget(w.Info,"Normal",saved.Windows[0].Bounds)))
                    throw new InvalidOperationException("Could not verify a single restored session window.");
            }
        }
        finally
        {
            foreach (var child in created)
                using (child) await CloseEditor(child);
        }
    }

    // Weak keys keep native handles in memory only while the captured
    // snapshot is live. No polling thread, no PID reuse or reboot inference.
    internal static string[] UnexpectedExits(AppSession previous) =>
        previous.Windows.Where(w => Probes.TryGetValue(w,out var probe) && probe.Failed)
            .Select(w => w.App).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private sealed class ExitProbe
    {
        private readonly SafeProcessHandle? _process;
        internal ExitProbe(uint pid,long start)
        {
            var handle = OpenProcess(0x1000 | 0x100000,false,pid); // QUERY_LIMITED_INFORMATION | SYNCHRONIZE
            if (!handle.IsInvalid && GetProcessTimes(handle,out long stamp,out _,out _,out _) && stamp == start)
                _process = handle;
            else handle.Dispose();
        }

        internal bool Failed
        {
            get
            {
                if (_process == null || WaitForSingleObject(_process,0) != 0) return false;
                return AppSession.AbnormalExit(true, GetExitCodeProcess(_process,out uint code),code);
            }
        }
    }

    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,uint pid);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle handle,out long created,
        out long exited,out long kernel,out long user);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle handle,uint timeout);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(SafeProcessHandle handle,out uint code);
}
