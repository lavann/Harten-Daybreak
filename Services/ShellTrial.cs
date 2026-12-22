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
    internal readonly EventWaitHandle Ready, Entered, Beat, Return, Home, Exercised, Disconnected, Recovered;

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
    internal static bool TestCase(string name) => name is "return" or "exit" or "stall" or "disconnect" or "not-ready";

    internal static async void Start(Application app, bool check)
    {
        int code = 1;
        var log = new List<string>();
        try
        {
            if (check && !Hosted) { app.Shutdown(2); return; }
            using var gate = new Mutex(false, @"Local\Harten.Daybreak.ShellTrial", out bool created);
            if (!created) throw new InvalidOperationException("A trial is already running.");
            if (!check && MessageBox.Show(
                "Use this trial only in a disposable Windows virtual machine. It switches to a temporary desktop for up to three minutes. Explorer stays open. Scratchpad text is discarded on exit.\n\nUse Return to Explorer or Ctrl+Shift+F11 to leave. Keep the VM console available for recovery.\n\nStart the trial?",
                "Daybreak Shell · VM trial", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes)
            { app.Shutdown(0); return; }

            string[] scenarios = check ? ["return", "exit", "stall", "disconnect", "not-ready"] : ["trial"];
            foreach (string scenario in scenarios)
                await Task.Run(() => Supervise(scenario, log));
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
                if (check && entered && clock.Elapsed.TotalSeconds > 40)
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
        }

        if (!back || !TrialDesktop.Active(TrialDesktop.Home) || TrialDesktop.Explorer() != explorer)
            throw new InvalidOperationException("Could not confirm the original Explorer window.");
        if (check && scenario == "not-ready" && !switched && !entered && closed &&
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
                _ => false
            };
            if (!expected || !signals.Exercised.WaitOne(0))
                throw new InvalidOperationException($"Unexpected exercise result for {scenario} ({reason}, exit {worker.ExitCode}, {Failure(worker.ExitCode)}).");
            log.Add($"PASS {scenario} · shell tools exercised, original Explorer desktop and window verified");
        }
    }

    private static string Failure(int code)
    {
        string step = code is >= 121 and <= 127 ? "calculator" : "desktop";
        return code switch
        {
            110 => "Start menu", 111 => "calculator launch", 112 => "monitor launch",
            113 => "minimise all", 114 => "calculator restore", 130 => "return button",
            >= 101 and <= 107 or >= 121 and <= 127 => step + " " + ((code % 10) switch
            {
                1 => "input desktop", 2 => "owner", 3 => "minimised", 4 => "bounds",
                5 => "visibility", 6 => "cloaking", _ => "hit test"
            }),
            _ => "worker lifecycle"
        };
    }
}
