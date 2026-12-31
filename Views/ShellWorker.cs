using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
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
            var memoryTarget=DaybreakMemory.Attach(supervisor,"Trial supervisor");
            var signals = new TrialSignals(id, false);
            var home = TrialDesktop.OpenHome();
            var name = ShellTrial.DesktopName(id);
            // Independent of both the WPF message pump and the supervisor's timer.
            var rescue = new Thread(() => Rescue(supervisor, home, signals, name, scenario))
                { IsBackground = true, Name = "Explorer recovery" };
            rescue.Start();
            Theme.Apply("Harten");
            var apps = new TrialApps(id);
            var view = new ShellHome(trial: true);
            view.SwitchDesktop = name;
            view.AttachApps(apps);
            app.MainWindow = view;
            bool done = false, tested = false;
            int exitCode = 0;
            // Diagnostic breadcrumbs only for the disposable VM. Keep paths,
            // message text and user data out of the report.
            void Trace(Exception? error=null)
            {
                if (scenario=="trial" || !ShellTrial.Hosted) return;
                try
                {
                    string detail=error==null ? "" : error.GetType().Name+" "+
                        string.Join(" > ",new StackTrace(error,false).GetFrames().Take(24)
                            .Select(f=>f.GetMethod()?.DeclaringType?.Name+"."+f.GetMethod()?.Name));
                    File.WriteAllText(ShellTrial.TracePath(id),$"Stage {exitCode} {detail}");
                }
                catch (Exception) { }
            }
            if (scenario!="trial")
            {
                app.DispatcherUnhandledException+=(_,e)=>Trace(e.Exception);
                AppDomain.CurrentDomain.UnhandledException+=(_,e)=>Trace(e.ExceptionObject as Exception);
            }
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
                memoryTarget.Dispose();
                timer.Stop();
                apps.Dispose();
                app.Shutdown(exitCode);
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
                apps.Poll();
                if (scenario == "trial" || tested) return;
                tested = true;
                view.Dispatcher.InvokeAsync(async () =>
                {
                    if (done || signals.Home.WaitOne(0)) return;
                    try { await Exercise(view, apps, signals, name, scenario, n => {exitCode = n;Trace();}); }
                    catch (Exception ex)
                    {
                        Trace(ex);
                        if (exitCode == 0) exitCode = 100;
                        signals.Return.Set();
                    }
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
    private static async Task Exercise(ShellHome view, TrialApps apps, TrialSignals signals, string name, string scenario, Action<int> stage)
    {
        static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Visible(Window surface, int step)
        {
            nint hwnd = new WindowInteropHelper(surface).Handle;
            for (int pass = 0; pass < 40; pass++)
            {
                await Task.Delay(75);
                int status = TrialDesktop.SurfaceStatus(name, hwnd);
                if (status == 0) return;
                stage(step + status);
            }
            throw new InvalidOperationException();
        }
        if (!ShellTrial.Hosted) throw new InvalidOperationException();
        await Visible(view, 100);
        stage(110);
        view.StartButton.Invoke();
        await Task.Delay(100);
        if (view.StartPanel.Visibility != Visibility.Visible) throw new InvalidOperationException();
        stage(111);
        view.MenuRows.Press("calc");
        await Task.Delay(110);
        stage(112);
        view.MonitorButton.Invoke();
        await Task.Delay(110);
        var calc = view.Tool("calc");
        if (calc is not { IsVisible: true } || view.Tool("monitor")?.IsVisible != true)
            throw new InvalidOperationException();
        stage(113);
        view.HomeButton.Invoke();
        await Task.Delay(100);
        if (calc.IsVisible || view.Tool("monitor")?.IsVisible != false ||
            !TrialDesktop.Active(name)) throw new InvalidOperationException();
        stage(114);
        view.CalcButton.Invoke();
        if (!ReferenceEquals(calc, view.Tool("calc")) || !calc.IsVisible) throw new InvalidOperationException();
        await Visible(calc, 120);
        view.HomeButton.Invoke();
        await Task.Delay(120);
        await ExerciseApps(view, apps, stage, scenario == "return", name);
        signals.AppsExercised.Set();
        if (scenario == "return")
        {
            await ExerciseFiles(view, Visible, stage);
            await ExerciseTray(view, name, stage);
            stage(270);
            view.OpenTool("monitor");
            if (view.Tool("monitor") is not PerformanceWindow monitor) throw new InvalidOperationException();
            await Visible(monitor, 296);
            await monitor.ExerciseAsync();
            stage(271);
            Press(monitor.Tasks);
            if (view.Tool("tasks") is not TaskManagerWindow tasks || tasks.StartupTab.IsVisible ||
                tasks.EndTask.IsVisible || tasks.SystemTaskManager.IsVisible) throw new InvalidOperationException();
            await Visible(tasks, 276);
            await tasks.ExerciseResourcesAsync(readOnly:true);
            tasks.Close();
            stage(272);
            Press(monitor.Controls);
            if (view.Tool("controls") is not ControlCentre controls) throw new InvalidOperationException();
            await Visible(controls, 286);
            await controls.ExerciseDevicesAsync();
            controls.Close();
            monitor.Close();
            stage(273);
            await view.ExerciseActivity();
            stage(310);
            await view.ExerciseAgentsAsync();
            signals.TrayExercised.Set();
            stage(239);
            if (apps.Count != 1 || apps.Check("notepad", minimised: true) != 0)
                throw new InvalidOperationException();
            signals.FilesExercised.Set();
            await ExerciseArrange(view, apps, name, stage);
            stage(275);
            await view.ExerciseShellSessionAsync();
            stage(311);
            await view.ExerciseProjectsAsync();
            stage(312);
            await view.ExerciseSwitchAsync();
            stage(313);
            await view.ExerciseKeyboardAsync();
            stage(314);
            await view.ExerciseReadinessAsync();
            signals.Arranged.Set();
        }
        stage(0);
        switch (scenario)
        {
            case "timed":
                stage(315);
                await view.ExerciseEnduranceAsync(apps);
                stage(0);
                signals.Exercised.Set();
                break;
            case "return":
                stage(130);
                Press(view.ReturnButton);
                if (!view.ReturnRequested) throw new InvalidOperationException();
                stage(0);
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

    private static async Task ExerciseArrange(ShellHome view, TrialApps apps, string desktop, Action<int> stage)
    {
        static void Press(Button button)
        {
            if (!button.IsVisible || !button.IsEnabled) throw new InvalidOperationException();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        async Task Until(Func<bool> predicate)
        {
            for (int i = 0; i < 60; i++)
            {
                await Task.Delay(60);
                if (!TrialDesktop.Active(desktop)) throw new InvalidOperationException();
                if (predicate()) return;
            }
            throw new TimeoutException();
        }

        stage(270);
        if (!ShellTrial.Hosted || !TrialDesktop.Active(desktop)) throw new InvalidOperationException();
        view.OpenTool("notepad");
        await Until(() => apps.Check("notepad") == 0);
        var editor = apps.Arrangeable().Single(a => a.Key == "notepad");
        stage(271);
        view.OpenTool("note");
        await Until(() => view.Tool("note")?.IsVisible == true);
        var note = view.Tool("note")!;
        var second = new WindowInteropHelper(note).Handle;
        var screen = view.ArrangeScreens().Single(s => s.Primary);
        stage(272);
        view.ArrangeButton.Invoke();
        await Until(() => view.ArrangePanel?.IsVisible == true);
        var panel = view.ArrangePanel!;
        if (TrialDesktop.SurfaceStatus(desktop, new WindowInteropHelper(panel).Handle) != 0)
            throw new InvalidOperationException();
        stage(273);
        panel.Drag.IsChecked = true;
        panel.Drag.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (panel.Drag.IsChecked != true) throw new InvalidOperationException();
        panel.Sides.IsChecked = true;
        panel.Sides.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (panel.Sides.IsChecked != true || !panel.Sides.IsEnabled) throw new InvalidOperationException();
        panel.Drag.IsChecked = false;
        panel.Drag.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task<WindowPose> Snap(nint hwnd, SnapZone zone, int step)
        {
            stage(step);
            panel.Refresh(hwnd, screen.Device);
            var row = panel.Selected ?? throw new InvalidOperationException();
            if (row.Handle != hwnd) throw new InvalidOperationException();
            var before = row.Inspect() ?? throw new InvalidOperationException();
            var wanted = SnapLayout.Target(screen.Area, zone);
            Press(panel.ZoneButton(zone));
            stage(step + 1);
            await Until(() => !panel.Working);
            if (row.Inspect() is not { } pose || !WindowPlacement.Matches(pose, wanted, "Normal") ||
                !panel.UndoButton.IsEnabled) throw new InvalidOperationException();
            return before;
        }
        var beforeEditor = await Snap(editor.Handle, SnapZone.Left, 274);
        var beforeNote = await Snap(second, SnapZone.Right, 276);
        stage(278);
        var left = SnapLayout.Target(screen.Area, SnapZone.Left);
        if (WindowPlacement.Inspect(editor.Handle, () => apps.CanArrange(editor.Key, editor.Handle, editor.Pid))
            is not { } first || !WindowPlacement.Matches(first, left, "Normal")) throw new InvalidOperationException();
        // Bounds alone cannot establish that both applications are usable.
        // Check an input point in each after moving the manager out of the way.
        await Task.Delay(160);
        panel.Hide();
        stage(281);
        await Until(() => TrialDesktop.SurfaceStatus(desktop, editor.Handle, editor.Pid) == 0);
        stage(282);
        await Until(() => TrialDesktop.SurfaceStatus(desktop, second) == 0);
        panel.Show();
        async Task Undo(nint hwnd, WindowPose before, int step)
        {
            stage(step);
            panel.Refresh(hwnd);
            Press(panel.UndoButton);
            await Until(() => !panel.Working);
            if (panel.Selected?.Inspect() is not { } pose || !WindowPlacement.Matches(pose, before.Bounds, before.State))
                throw new InvalidOperationException();
        }
        await Undo(second, beforeNote, 279);
        await Undo(editor.Handle, beforeEditor, 280);
        panel.Refresh(editor.Handle, screen.Device);
        panel.SelectPartner(second);
        if (!panel.PairButton.IsEnabled) throw new InvalidOperationException("Side by side unavailable");
        Press(panel.PairButton);
        await Until(() => !panel.Working);
        var right = SnapLayout.Target(screen.Area, SnapZone.Right);
        if (panel.Selected?.Inspect() is not { } leftPose || !WindowPlacement.Matches(leftPose, left, "Normal") ||
            WindowPlacement.Inspect(second, () => view.Tool("note") == note) is not { } rightPose ||
            !WindowPlacement.Matches(rightPose, right, "Normal"))
            throw new InvalidOperationException("Side by side did not arrange both windows");
        await Undo(second, beforeNote, 279);
        await Undo(editor.Handle, beforeEditor, 280);
        panel.Close();
        note.Close();
    }

    private static async Task ExerciseTray(ShellHome view, string desktop, Action<int> stage)
    {
        static void Click(Button control)
        {
            if (!control.IsEnabled || !control.IsVisible ||
                !CommandBar.TaskbarProbe.Reachable(control, Window.GetWindow(control)!))
                throw new InvalidOperationException();
            control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        stage(262);
        if (!ShellTrial.Hosted || view.Tray is not { } tray || tray.Feed.Unread == 0 ||
            !tray.Feed.Items.Any(n => n.Key == "file-copied") ||
            TrialDesktop.SurfaceStatus(desktop, view.TaskbarHandle) != 0) throw new InvalidOperationException();
        stage(263);
        if(!CommandBar.TaskbarProbe.Reachable(view.TrayButton,Window.GetWindow(view.TrayButton.Parent!)!))throw new InvalidOperationException("Tray item unreachable.");
            view.TrayButton.Invoke();
        await Task.Delay(350);
        stage(264);
        if (tray.Panel is not { IsVisible: true, ShowingAlerts: false } panel || panel.ExplorerLinks.IsVisible ||
            TrialDesktop.SurfaceStatus(desktop, new WindowInteropHelper(panel).Handle) != 0)
            throw new InvalidOperationException();
        stage(265);
        Click(panel.AlertPage);
        await Task.Delay(120);
        if (!panel.ShowingAlerts || panel.Alerts.Children.Count != tray.Feed.Items.Count)
            throw new InvalidOperationException();
        stage(266);
        Click(panel.ReadButton);
        if (tray.Feed.Unread != 0 || panel.ReadButton.IsEnabled) throw new InvalidOperationException();
        stage(267);
        Click(panel.QuietButton);
        Click(panel.DismissButton);
        tray.Feed.Post("quiet-check", "Quiet mode", "This message should stay in history.");
        if (tray.BannerVisible || tray.Visible || tray.Feed.Unread != 1 || !tray.Feed.Quiet)
            throw new InvalidOperationException();
        stage(268);
        tray.SetQuiet(false);
        tray.Feed.Post("trial-check", "System monitor", "Test reading available.", "monitor");
        await Task.Delay(180);
        if (!tray.BannerVisible || tray.Feed.Unread != 2) throw new InvalidOperationException();
        if(!CommandBar.TaskbarProbe.Reachable(view.NotificationsButton,Window.GetWindow(view.NotificationsButton.Parent!)!))throw new InvalidOperationException("Tray item unreachable.");
            view.NotificationsButton.Invoke();
        await Task.Delay(200);
        stage(269);
        if (tray.BannerVisible || tray.Panel is not { ShowingAlerts: true } history)
            throw new InvalidOperationException();
        var remove = CommandBar.TaskbarProbe.Find(history, "Dismiss notification");
        if (remove == null) throw new InvalidOperationException();
        Click(remove);
        if (tray.Feed.Unread != 1) throw new InvalidOperationException();
        Click(history.ClearButton);
        if (tray.Feed.Items.Count != 0 || tray.Feed.Unread != 0) throw new InvalidOperationException();
        Click(history.DismissButton);
    }

    private static async Task ExerciseFiles(ShellHome view, Func<Window, int, Task> visible, Action<int> stage)
    {

        if (!ShellTrial.Hosted) throw new InvalidOperationException();
        stage(230);
        var scratch = Directory.CreateTempSubdirectory("daybreak-files-vm-");
        var studio = scratch.CreateSubdirectory("Design studio");
        var artwork = studio.CreateSubdirectory("Artwork");
        var contracts = studio.CreateSubdirectory("Contracts");
        var releases = studio.CreateSubdirectory("Release notes");
        const string brief = "Autumn collection\n\nPrepare the illustrated cover and colour palette for Friday’s review.\n";
        var samples = new Dictionary<string, string>
        {
            [Path.Combine(studio.FullName, "Launch brief.txt")] = brief,
            [Path.Combine(studio.FullName, "Review checklist.txt")] = "Check the cover, captions and colour contrast.\n",
            [Path.Combine(studio.FullName, "Typography.txt")] = "Use a clear type hierarchy and generous margins.\n",
            [Path.Combine(studio.FullName, "Milestones.csv")] = "Milestone,Day\nProof,Wednesday\nReview,Friday\n",
            [Path.Combine(artwork.FullName, "Brand colours.txt")] = "Forest, gold and warm ivory.\n",
            [Path.Combine(artwork.FullName, "Icon guidelines.txt")] = "Use a consistent stroke on a 24-pixel grid.\n",
            [Path.Combine(artwork.FullName, "Typography notes.txt")] = "Use the title face for chapter headings.\n"
        };
        foreach (var (path, text) in samples) File.WriteAllText(path, text);
        view.FilesFolder = studio.FullName;
        stage(229);
        await view.ExercisePersonalisationAsync(studio.FullName);
        stage(231);
        view.StartButton.Invoke();
        await Task.Delay(120);
        view.MenuRows.Press("files");
        stage(232);
        if (view.Tool("files") is not FilesWindow files) throw new InvalidOperationException();
        await visible(files, 240);
        nint handle = new WindowInteropHelper(files).Handle;
        stage(233);
        await files.ExerciseAsync();
        await files.ExerciseSessionAsync();
        stage(234);
        view.HomeButton.Invoke();
        await Task.Delay(120);
        if (files.IsVisible) throw new InvalidOperationException();
        stage(235);
        view.FilesButton.Invoke();
        if (!ReferenceEquals(files, view.Tool("files")) || new WindowInteropHelper(files).Handle != handle)
            throw new InvalidOperationException();
        await visible(files, 250);
        stage(236);
        files.Close();
        if (files.IsVisible || view.Tool("files") != null) throw new InvalidOperationException();
        view.FilesFolder = null;
        stage(230);
        await view.ExerciseShellBarStyleAsync();

        // Only remove the named fixtures in our own temporary directories.
        // An unexpected file makes the non-recursive directory deletion fail.
        stage(237);
        foreach (var directory in new[] { scratch, studio, artwork, contracts, releases })
            if (FileInventory.ExcludedAttributes(File.GetAttributes(directory.FullName)))
                throw new IOException("Unexpected fixture directory attributes.");
        samples.Add(Path.Combine(artwork.FullName, "Launch brief.txt"), brief);
        foreach (var (path, text) in samples)
            if (FileInventory.ExcludedAttributes(File.GetAttributes(path)) || File.ReadAllText(path) != text)
                throw new IOException("Unexpected Files fixture.");
        stage(238);
        foreach (var path in samples.Keys) File.Delete(path);
        foreach (var directory in new[] { artwork, contracts, releases, studio, scratch }) directory.Delete();
    }

    // Raising a WPF routed event while another process has the foreground
    // bypasses the window activation that accompanies an actual dock click.
    // Exercise that path only on our own active, disposable CI desktop.
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseEvent
    {
        public uint Type;
        public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public nuint Extra;
    }

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, [In] MouseEvent[] events, int size);

    private static void ClickTrialDock(BarItem button, string desktop)
    {
        if (!ShellTrial.Hosted || !desktop.StartsWith("DaybreakTrial-", StringComparison.Ordinal) ||
            !TrialDesktop.Active(desktop) || !TrialDesktop.On(desktop) ||
            Window.GetWindow(button.Parent!) is not { } owner || !CommandBar.TaskbarProbe.Reachable(button, owner))
            throw new InvalidOperationException("The disposable dock is unavailable.");
        var p = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
        if (!SetCursorPos((int)p.X, (int)p.Y) || !TrialDesktop.Active(desktop) ||
            !CommandBar.TaskbarProbe.Reachable(button, owner) ||
            SendInput(2, [new() { Mouse = new() { Flags = 2 } }, new() { Mouse = new() { Flags = 4 } }],
                Marshal.SizeOf<MouseEvent>()) != 2)
            throw new InvalidOperationException("The disposable dock did not receive its click.");
    }

    private static async Task ExerciseApps(ShellHome view, TrialApps apps, Action<int> stage, bool checkAbout, string desktop)
    {
        async Task Verify(string key, int step, bool minimised = false)
        {
            for (int pass = 0; pass < 80; pass++)
            {
                await Task.Delay(100);
                apps.Poll();
                int status = apps.Check(key, minimised);
                stage(step + status);
                if (apps.Failure != 0)
                {
                    stage(apps.Failure);
                    throw new InvalidOperationException();
                }
                if (status == 0 && apps.State(key) == (minimised ? TrialAppState.Minimised : TrialAppState.Active))
                    return;
            }
            throw new TimeoutException();
        }

        stage(140);
        const string editor = "notepad", symbols = "charmap";
        _ = view.AppStart(editor);
        _ = view.AppDock(symbols);
        stage(141);
        view.StartButton.Invoke();
        await Task.Delay(120);
        view.MenuRows.Press(editor);
        await Verify(editor, 150);
        int first = apps.ProcessId(editor);
        view.AppDock(symbols).Invoke();
        await Verify(symbols, 160);
        int second = apps.ProcessId(symbols);
        stage(142);
        if (first <= 0 || second <= 0 || first == second || apps.Count != 2)
            throw new InvalidOperationException();
        ClickTrialDock(view.AppDock(editor), desktop);
        await Verify(editor, 170);
        if (checkAbout)
        {
            stage(260);
            apps.CheckMaximised(editor, request: true);
            for (int i = 0; i < 30 && !apps.CheckMaximised(editor); i++) await Task.Delay(75);
            await Task.Delay(250);
            if (!apps.CheckMaximised(editor)) throw new InvalidOperationException();
            stage(261);
            var dock = view.AppDock(editor);
            if (TrialDesktop.SurfaceStatus(desktop, view.TaskbarHandle) != 0 ||
                !CommandBar.TaskbarProbe.Reachable(dock, Window.GetWindow(dock.Parent!)!)) throw new InvalidOperationException();
        }
        view.AppDock(editor).Invoke();
        await Verify(editor, 180, minimised: true);
        view.AppDock(editor).Invoke();
        await Verify(editor, 190);
        stage(144);
        if (apps.ProcessId(editor) != first || apps.ProcessId(symbols) != second)
            throw new InvalidOperationException();
        view.HomeButton.Invoke();
        await Verify(symbols, 200, minimised: true);
        await Verify(editor, 200, minimised: true);
        view.AppDock(symbols).Invoke();
        await Verify(symbols, 210);
        async Task Close(string key)
        {
            stage(143);
            view.CloseApp(key);
            for (int pass = 0; pass < 50 && apps.ProcessId(key) != 0; pass++)
            {
                await Task.Delay(100);
                apps.Poll();
            }
            if (apps.ProcessId(key) != 0 || apps.State(key) != TrialAppState.Closed)
                throw new InvalidOperationException();
        }
        await Close(symbols);
        if (checkAbout)
        {
            stage(220);
            view.AppDock("winver").Invoke();
            await Verify("winver", 220);
            await Close("winver");
        }
        // Deliberately leave the other app running through every recovery path.
        stage(145);
        if (apps.Count != 1 || apps.Check(editor, minimised: true) != 0)
            throw new InvalidOperationException();
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd, int id);
}
