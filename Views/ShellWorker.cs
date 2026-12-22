using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Daybreak;

// The worker can only join a new Daybreak trial with a live, same-session
// supervisor running from the same path. There is no arbitrary app launcher.
internal static class ShellWorker
{
    private const int EmergencyKey = 0x4453;

    internal static void Start(Application app, string[] args)
    {
        try
        {
            if (args is not ["--shell-display", var id, var parent, var scenario] ||
                !Guid.TryParseExact(id, "N", out _) || !int.TryParse(parent, out int pid) ||
                pid <= 0 || pid == Environment.ProcessId ||
                (scenario != "trial" && (!ShellTrial.Hosted || !ShellTrial.TestCase(scenario))) ||
                !TrialDesktop.On(ShellTrial.DesktopName(id))) { app.Shutdown(60); return; }

            var supervisor = Process.GetProcessById(pid);
            using var self = Process.GetCurrentProcess();
            if (supervisor.SessionId != self.SessionId || supervisor.StartTime > self.StartTime ||
                !string.Equals(supervisor.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            { app.Shutdown(61); return; }
            var signals = new TrialSignals(id, false);
            var home = TrialDesktop.OpenHome();
            var name = ShellTrial.DesktopName(id);
            // Independent of both the WPF message pump and the supervisor's timer.
            var rescue = new Thread(() => Rescue(supervisor, home, signals, name, scenario))
                { IsBackground = true, Name = "Explorer recovery" };
            rescue.Start();
            Theme.Apply("Harten");
            var view = new ShellHome(trial: true);
            app.MainWindow = view;
            bool done = false, tested = false;
            var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(250) };
            var starting = Stopwatch.StartNew();
            nint handle = 0;

            nint Hotkey(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
            {
                if (message == 0x0312 && wParam == EmergencyKey)
                {
                    handled = true;
                    signals.Return.Set();
                }
                return 0;
            }

            view.Closing += (_, e) =>
            {
                // Keep the trial visible until recovery has actually succeeded.
                if (done) return;
                e.Cancel = true;
                signals.Return.Set();
            };
            view.Closed += (_, _) =>
            {
                timer.Stop();
                app.Shutdown(0);
            };

            timer.Tick += (_, _) =>
            {
                if (done) return;
                if (signals.Home.WaitOne(0))
                {
                    done = true;
                    UnregisterHotKey(handle, EmergencyKey);
                    view.Close();
                    return;
                }
                if (!signals.Entered.WaitOne(0))
                {
                    if (starting.Elapsed.TotalSeconds > ShellRecovery.StartSeconds + 2) signals.Return.Set();
                    return;
                }
                signals.Beat.Set();
                if (scenario == "trial" || tested) return;
                tested = true;
                view.Dispatcher.InvokeAsync(() =>
                {
                    if (done || signals.Home.WaitOne(0)) return;
                    try { Exercise(view, signals, name, scenario); }
                    catch (Exception) { signals.Return.Set(); }
                }, DispatcherPriority.ContextIdle);
            };

            view.ContentRendered += (_, _) =>
            {
                if (timer.IsEnabled || scenario == "not-ready") return;
                handle = new WindowInteropHelper(view).Handle;
                if (!TrialDesktop.OwnSurface(name, handle) || view.ActualHeight < 320 || view.ActualWidth < 480 ||
                    !RegisterHotKey(handle, EmergencyKey, 0x4006, 0x7A)) // Ctrl+Shift+F11, no repeats
                {
                    app.Shutdown(62);
                    return;
                }
                HwndSource.FromHwnd(handle)!.AddHook(Hotkey);
                timer.Start();
                signals.Ready.Set();
            };
            view.Show();
        }
        catch (Exception) { app.Shutdown(63); }
    }

    private static void Rescue(Process parent, TrialDesktop.Desktop home, TrialSignals signals, string name, string scenario)
    {
        var lifetime = Stopwatch.StartNew();
        try
        {
            while (!signals.Home.WaitOne(150))
            {
                if (!parent.HasExited && !signals.Disconnected.WaitOne(0) &&
                    lifetime.Elapsed.TotalSeconds < ShellRecovery.SessionSeconds + ShellRecovery.StartSeconds + 5)
                    continue;
                if (TrialDesktop.Return(home, name, scenario != "trial", out bool switched))
                {
                    if (switched) signals.Recovered.Set();
                    signals.Home.Set();
                }
                break;
            }
            // This watchdog runs only inside the disposable shell process.
            // Give its dispatcher a chance to exit normally. If the UI never
            // rendered or remains hung after recovery, retire this worker.
            if (signals.Home.WaitOne(0))
            {
                Thread.Sleep(3500);
                if (!TrialDesktop.Active(name) || TrialDesktop.Return(home, name, scenario != "trial", out _))
                    Environment.Exit(74);
            }
        }
        finally
        {
            parent.Dispose();
            home.Dispose();
        }
    }

    // Only in a disposable hosted runner. Drive the real WPF commands on
    // this worker's own windows, with no simulated global input.
    private static void Exercise(ShellHome view, TrialSignals signals, string name, string scenario)
    {
        static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!ShellTrial.Hosted || !TrialDesktop.Presented(name, new WindowInteropHelper(view).Handle))
            throw new InvalidOperationException();
        Press(view.StartButton);
        if (view.StartPanel.Visibility != Visibility.Visible) throw new InvalidOperationException();
        Press(view.StartCalc);
        Press(view.MonitorButton);
        var calc = view.Tool("calc");
        if (calc is not { IsVisible: true } || view.Tool("monitor")?.IsVisible != true)
            throw new InvalidOperationException();
        Press(view.HomeButton);
        if (calc.IsVisible || view.Tool("monitor")?.IsVisible != false) throw new InvalidOperationException();
        Press(view.CalcButton);
        if (!ReferenceEquals(calc, view.Tool("calc")) || !calc.IsVisible ||
            !TrialDesktop.Presented(name, new WindowInteropHelper(calc).Handle))
            throw new InvalidOperationException();
        switch (scenario)
        {
            case "return":
                Press(view.ReturnButton);
                if (!view.ReturnRequested) throw new InvalidOperationException();
                signals.Exercised.Set();
                break;
            case "exit":
                // Terminate only this synthetic worker, exactly as a lost shell would disappear.
                signals.Exercised.Set();
                Environment.Exit(73);
                break;
            case "stall":
                signals.Exercised.Set();
                // Exercise an unresponsive dispatcher that cannot close itself.
                Thread.Sleep(Timeout.Infinite);
                break;
            case "disconnect":
                // Ask the worker's independent return path to act before the supervisor.
                signals.Exercised.Set();
                signals.Disconnected.Set();
                break;
        }
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd, int id);
}
