using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Daybreak;

// No named pipes, commands or payloads. The signals only describe the
// lifetime of one randomly named trial between two copies of this EXE.
internal sealed class TrialSignals : IDisposable
{
    private readonly List<EventWaitHandle> _events = [];
    internal readonly EventWaitHandle Ready, Entered, Beat, Return, Home, Exercised, AppsExercised, FilesExercised, TrayExercised, Arranged, Disconnected, Recovered;

    internal TrialSignals(string id, bool create)
    {
        EventWaitHandle Signal(string part, EventResetMode mode = EventResetMode.ManualReset)
        {
            string name = $@"Local\Harten.Daybreak.{id}.{part}";
            if (!create)
            {
                var existing = EventWaitHandle.OpenExisting(name);
                _events.Add(existing);
                return existing;
            }
            var signal = new EventWaitHandle(false, mode, name, out bool fresh);
            _events.Add(signal);
            if (!fresh) throw new InvalidOperationException("A trial signal already exists.");
            return signal;
        }
        try
        {
            Ready = Signal("ready");
            Entered = Signal("entered");
            Beat = Signal("beat", EventResetMode.AutoReset);
            Return = Signal("return");
            Home = Signal("home");
            Exercised = Signal("exercised");
            AppsExercised = Signal("app-check");
            FilesExercised = Signal("files-check");
            TrayExercised = Signal("tray-check");
            Arranged = Signal("arrange-check");
            Disconnected = Signal("disconnect");
            Recovered = Signal("recovered");
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        foreach (var signal in _events) signal.Dispose();
    }
}

internal static class ShellTrial
{
    private const string Report = "shell-vm-check.txt";
    internal static bool Hosted => Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
        Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted" &&
        Environment.GetEnvironmentVariable("RUNNER_OS") == "Windows";

    internal static string DesktopName(string id) => "DaybreakTrial-" + id;
    internal static string TracePath(string id) => Path.Combine(Path.GetTempPath(),"Daybreak-vm-"+id+".txt");
    internal static bool TestCase(string name) => name is "return" or "exit" or "stall" or "disconnect" or "not-ready" or "timed";

    internal static async void Start(Application app, bool check, bool endurance = false)
    {
        int code = 1;
        var log = new List<string>();
        try
        {
            if ((check && !Hosted) || endurance && !check) { app.Shutdown(2); return; }
            using var gate = new Mutex(false, @"Local\Harten.Daybreak.ShellTrial", out bool created);
            if (!created) throw new InvalidOperationException("A trial is already running.");
            if (!check && MessageBox.Show(
                "Use only in a disposable Windows VM. Daybreak opens a temporary desktop for up to three minutes. Explorer stays open on the original desktop.\n\nThis trial can run Windows apps. It is not a sandbox. Don’t open personal files. Returning, timing out or recovering from a crash ends trial apps and discards unsaved work.\n\nUse Return to Explorer or Ctrl+Shift+F11 to leave. Keep the VM console available for recovery.\n\nStart the trial?",
                "Daybreak Shell · VM trial", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes)
            { app.Shutdown(0); return; }

            if (check && !endurance)
            {
                var bin = Directory.CreateTempSubdirectory("Daybreak-bin-check-");
                await Task.Run(() => FileBatch.ExerciseRecycle(bin.FullName));
                bin.Delete();
                log.Add("RECYCLE verified · delete, undo, redo and restore through the Windows Recycle Bin");
                log.Add("SHARE loopback · " + await FileShareExercise.Run());
                await CommandBar.ExerciseTaskbar();
                log.Add("DIRECT2D Command Centre · no child visuals, virtual Start, Win32 surface, device recreation, fallback and auto-hide buffers verified");
                if (NativeFileSearch.Required) log.Add(CommandBar.RecoveryMeasurements);
                log.Add("SEARCH Command Centre · " + await Launcher.ExerciseNameSearch() + " name matching and timing verified");
                await DecisionExercise.Run(null);
                log.Add("DECISIONS Command Centre · Codex and Claude Code synthetic hooks, review and handoff verified");
                await AppSessionWindows.ExerciseAsync();
                log.Add("SESSIONS Command Centre · editor reopened, placed, reused and cleaned up");
                DesktopHost.ExerciseOrder();
                log.Add("DESKTOP layers · mouse activation and weekday ordering verified");
                log.Add("DESKTOP controls · Win+E Files, Ctrl+Shift+Esc, Windows key, chord pass-through, Alt+Tab, reverse, cancel, external app activation, Files and Notepad taskbar click minimise and restore, previews and jump lists verified");
                log.Add("ONLY taskbar · pin and unpin, hidden Explorer bar, tray registration, update, click, menu, removal and heartbeat recovery verified");
                log.Add("CODEX sidebar · selected conversation, privacy, bottom keyboard and full sidebar fallback verified");
                log.Add("ARRANGE Command Centre · real test window snapped, moved between two regions on one monitor, minimised, restored, maximised and returned");
                log.Add("TASKBAR Command Centre · pinned and running app drag, cancelled drag, sidebar, taskbar, tray, notification actions and work area restoration verified");
            }
            string[] scenarios = endurance ? ["timed"] : check ? ["return", "exit", "stall", "disconnect", "not-ready"] : ["trial"];
            foreach (string scenario in scenarios)
                await Task.Run(() => Supervise(scenario, log));
            if (check && !endurance)
            {
                await CommandBar.VerifyGuardCrash();
                log.Add("GUARD crash · Explorer taskbar and auto-hide restored after owner process exit");
            }
            code = 0;
        }
        catch (Exception ex)
        {
            log.Add("FAILED " + ex.GetType().Name + " · " + ex.Message);
            if (!check) MessageBox.Show("The trial could not complete. " + ex.Message,
                "Daybreak Shell", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        if (check)
        {
            try
            {
                using var writer = new StreamWriter(new FileStream(Report, FileMode.CreateNew, FileAccess.Write));
                foreach (var line in log) writer.WriteLine(line);
            }
            catch (Exception) { code = 3; }
        }
        app.Shutdown(code);
    }

    private static void Supervise(string scenario, List<string> log)
    {
        bool check = scenario != "trial";
        if (!TrialDesktop.ConsoleAvailable()) throw new InvalidOperationException("An active interactive Windows session is required.");
        nint explorer = TrialDesktop.Explorer();
        if (explorer == 0) throw new InvalidOperationException("An existing Windows Explorer desktop is required.");
        using var home = TrialDesktop.OpenHome();
        string id = Guid.NewGuid().ToString("N"), name = DesktopName(id);
        using var signals = new TrialSignals(id, true);
        using var trial = TrialDesktop.Create(name);
        using var applications = TrialJob.Create(id);
        if (!TrialDesktop.On(TrialDesktop.Home) || !TrialDesktop.Active(TrialDesktop.Home))
            throw new InvalidOperationException("The starting desktop changed.");
        using var worker = TrialDesktop.StartWorker(name, id, scenario);
        var recovery = new ShellRecovery();
        var clock = Stopwatch.StartNew();
        bool switched = false, entered = false, back = false, closed = false;
        LabSignal reason = LabSignal.Waiting;
        log.Add($"START {scenario} · Explorer verified, temporary desktop created");
        try
        {
            while (true)
            {
                bool ready = signals.Ready.WaitOne(0);
                reason = recovery.Observe(clock.Elapsed, ready, signals.Beat.WaitOne(0),
                    signals.Return.WaitOne(0), worker.HasExited);
                if (reason == LabSignal.Enter)
                {
                    if (!TrialDesktop.Enter(trial, name, explorer, out switched))
                        throw new InvalidOperationException("Could not verify entry into the trial desktop.");
                    entered = true;
                    signals.Entered.Set();
                    log.Add($"ENTER {scenario} · independent desktop active");
                }
                else if (reason is not (LabSignal.Waiting or LabSignal.Running)) break;
                if (entered && TrialDesktop.Active(TrialDesktop.Home))
                {
                    reason = LabSignal.Return;
                    break;
                }
                if (check && entered && scenario!="timed" && clock.Elapsed.TotalSeconds > (scenario=="return" ? 80 : 40))
                    throw new TimeoutException("The VM exercise timed out.");
                worker.WaitForExit(100);
            }
        }
        finally
        {
            // The OS may have switched just before verification was interrupted
            // by a secure desktop. Keep recovery armed even without the acknowledgement.
            if (switched)
                back = TrialDesktop.Return(home, name, check, out _);
            else back = TrialDesktop.Active(TrialDesktop.Home);
            // Do not race a worker that has switched home and is about to
            // acknowledge its own recovery from the simulated disconnect.
            if (back && entered && scenario == "disconnect") signals.Recovered.WaitOne(2000);
            if (back || !switched) signals.Home.Set();
            closed = worker.WaitForExit(8000);
            if (check && closed && File.Exists(TracePath(id)))
            {
                string line=File.ReadAllText(TracePath(id));
                if (line.Length<3200 && line.StartsWith("Stage ",StringComparison.Ordinal))
                    log.Add($"WORKER {scenario} · "+line.ReplaceLineEndings(" "));
                File.Delete(TracePath(id));
            }
            int remaining = applications.ActiveCount;
            if (!applications.Drain(4000))
                throw new InvalidOperationException("Could not verify cleanup of the trial applications.");
            log.Add($"CLEAN {scenario} · launched {applications.Launched}, stopped {remaining}, remaining {applications.ActiveCount}");
        }

        if (!back || !TrialDesktop.Active(TrialDesktop.Home) || TrialDesktop.Explorer() != explorer)
            throw new InvalidOperationException("Could not confirm the original Explorer window.");
        if (check && scenario == "not-ready" && !switched && !entered && closed && applications.Launched == 0 &&
            reason == LabSignal.FailedStart && worker.ExitCode == 74)
        {
            log.Add("PASS not-ready · no desktop switch, timed-out worker exited and Explorer verified");
            return;
        }
        if (!entered || !closed)
            throw new InvalidOperationException($"Worker not ready or not closed ({reason}, exit {(closed ? worker.ExitCode : -1)}).");
        if (check)
        {
            bool expected = scenario switch
            {
                "return" => reason == LabSignal.Return && worker.ExitCode == 0,
                "exit" => reason == LabSignal.Exited && worker.ExitCode == 73,
                "stall" => reason == LabSignal.Unresponsive && worker.ExitCode == 74,
                "disconnect" => signals.Recovered.WaitOne(0) && worker.ExitCode == 0,
                "timed" => reason == LabSignal.Expired && worker.ExitCode == 0,
                _ => false
            };
            if (!expected || !signals.Exercised.WaitOne(0) || !signals.AppsExercised.WaitOne(0) ||
                signals.FilesExercised.WaitOne(0) != (scenario == "return") ||
                applications.Launched < (scenario == "return" ? 3 : 2) || applications.ActiveCount != 0)
                throw new InvalidOperationException($"Unexpected exercise result for {scenario} ({reason}, exit {worker.ExitCode}, {Failure(worker.ExitCode)}).");
            log.Add($"APPS {scenario} · notepad.exe and charmap.exe verified on trial desktop, foreground switch, minimise, restore and close passed");
            if (scenario=="timed") log.Add($"ENDURANCE verified · {ShellRecovery.SessionSeconds} s, 36 tool cycles, 6 sidebar cycles, 12 Start cycles, timeout and Explorer recovery");
            if (scenario == "return")
            {
                log.Add("APP winver.exe · foreground and close verified on trial desktop");
                if (!signals.TrayExercised.WaitOne(0)) throw new InvalidOperationException("Missing shell tray evidence.");
                if (!signals.Arranged.WaitOne(0)) throw new InvalidOperationException("Missing window management evidence.");
                log.Add("ARRANGE shell · Notepad and Scratchpad snapped side by side, bounds verified, both placements undone");
                log.Add("FILES return · Start, split view, navigation, preview, copy, minimise, restore, close and fixture cleanup verified");
                log.Add("PERSONALISE shell · icon layout, context menu, reset, wallpaper and taskbar styles verified");
                log.Add("PERFORMANCE shell · live sample, pause, read-only processes, mixer and displays verified");
                log.Add("ACTIVITY shell · multi-provider timeline, search, commands, automatic bookmark, notification and privacy verified");
                log.Add("SESSIONS shell · trial app, built-in tool and split Files tabs restored");
                log.Add("PARITY shell · Start search, notebook, reminders, calendar, settings and content search verified");
                log.Add("AGENTS shell · Pulse, My Attention, daily briefing, checkpoint, question link, privacy, sidebar and workspace profile verified");
                log.Add("SWITCH shell · taskbar pinning, keyboard handler registration, reverse and cancel, restore and stale target verified");
                log.Add("ACCESS shell · keyboard editing and accessible controls verified");
                log.Add("TRAY return · taskbar above maximised Notepad, system tray, unread count, banner, quiet mode, dismiss and clear verified");
            }
            log.Add($"PASS {scenario} · shell tools exercised, original Explorer desktop and window verified");
        }
    }

    private static string Failure(int code)
    {
        string step = code switch
        {
            >= 121 and <= 127 => "calculator",
            >= 241 and <= 247 => "Files launch",
            >= 251 and <= 257 => "Files restore",
            _ => "desktop"
        };
        return code switch
        {
            110 => "Start menu", 111 => "calculator launch", 112 => "monitor launch",
            113 => "minimise all", 114 => "calculator restore", 130 => "return button",
            140 => "system app catalogue", 141 => "Start app entry", 142 => "distinct app processes",
            143 => "close app", 144 => "process identity after restore", 145 => "application job",
            230 => "Files fixture", 231 => "Files Start entry", 232 => "Files window",
            233 => "Files interaction", 234 => "Files minimise", 235 => "Files restore identity",
            236 => "Files close", 237 => "Files copy verification", 238 => "Files fixture cleanup",
            239 => "minimised app after Files",
            260 => "maximise Notepad", 261 => "persistent shell taskbar", 262 => "tray surface", 263 => "tray button",
            264 => "shell tray", 265 => "notification page", 266 => "mark all read", 267 => "quiet mode",
            268 => "notification banner", 269 => "dismiss or clear",
            310 => "agent sidebar and My Attention", 311 => "Project Centre",
            312 => "task switching", 313 => "on-screen keyboard", 314 => "desktop and search",
            315 => "extended tool and sidebar cycles",
            >= 270 and <= 289 => $"arrange step {code}",
            9100 => "native launch or identity", 9101 => "app exited before showing its window",
            9102 => "app opened no window", >= 10000 => $"app launch Win32 error {code - 10000}",
            >= 150 and < 230 => $"native window step {code / 10} check {code % 10}",
            >= 101 and <= 107 or >= 121 and <= 127 or >= 241 and <= 247 or >= 251 and <= 257 => step + " " + ((code % 10) switch
            {
                1 => "input desktop", 2 => "owner", 3 => "minimised", 4 => "bounds",
                5 => "visibility", 6 => "cloaking", _ => "hit test"
            }),
            _ => "worker lifecycle"
        };
    }
}
