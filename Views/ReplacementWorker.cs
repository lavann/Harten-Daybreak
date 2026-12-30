using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Daybreak;

internal static class ReplacementWorker
{
    [DllImport("user32.dll")] private static extern nint GetShellWindow();

    internal static bool Running
    {
        get
        {
            using var instance=new Mutex(false,ReplacementRules.Instance,out bool created);
            return !created;
        }
    }

    // The portable launcher starts this worker on WinSta0\Default. It is not
    // the timed trial worker, and cannot attach to an existing Explorer shell.
    internal static async void Start(Application app,string[] args)
    {
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        if (args is not ["--shell-session",var id,var parent] || !Guid.TryParseExact(id,"N",out _) ||
            !int.TryParse(parent,out int pid) || pid<=0 || pid==Environment.ProcessId ||
            !Running || !TrialDesktop.On(TrialDesktop.Home) || GetShellWindow()!=0)
        { app.Shutdown(30); return; }

        try
        {
            string launcher=Path.Combine(AppContext.BaseDirectory,ReplacementRules.Launcher);
            using var supervisor=Process.GetProcessById(pid);
            using var self=Process.GetCurrentProcess();
            using var exclusive=new Mutex(false,@"Local\Harten.Daybreak.448a3004",out bool created);
            if (!created || !ReplacementRules.Selected(launcher) || File.Exists(ReplacementRules.Marker) ||
                supervisor.StartTime>self.StartTime || supervisor.SessionId!=self.SessionId || self.SessionId==0 ||
                !string.Equals(supervisor.MainModule?.FileName,launcher,StringComparison.OrdinalIgnoreCase))
            { app.Shutdown(31); return; }

            var reference=ShellTrial.Hosted && Environment.GetEnvironmentVariable("DAYBREAK_GUEST_TEST")=="baseline";
            using var memoryTarget=DaybreakMemory.Attach(supervisor,reference?"Managed shell supervisor":"Rust shell supervisor");
            EventWaitHandle Open(string name)=>EventWaitHandle.OpenExisting($@"Local\Harten.Daybreak.{id}.{name}");
            using var ready=Open("ready");
            using var beat=Open("beat");
            using var leave=Open("return");
            using var stop=Open("home");
            using var ending=Open("ending");
            bool done=false;
            bool Supervised() => !Volatile.Read(ref done) && !supervisor.HasExited && GetShellWindow()==0;
            // Logon can start the shell before the input desktop switches.
            while (!TrialDesktop.Active(TrialDesktop.Home) && Supervised() && !stop.WaitOne(0)) await Task.Delay(150);
            if (!Supervised() || stop.WaitOne(0)) { app.Shutdown(32); return; }
            Theme.Apply("Harten");
            var view=new ShellHome(trial:true,supervised:Supervised);
            app.MainWindow=view;
            var closed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            view.Closed+=(_,_)=>closed.TrySetResult();
            view.Closing+=(_,e)=>{
                if (!done && !ending.WaitOne(0) && !app.Dispatcher.HasShutdownStarted)
                {
                    e.Cancel=true;
                    if (view.ReturnRequested) leave.Set();
                }
            };
            bool emergency=false;
            var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval=TimeSpan.FromMilliseconds(300) };
            timer.Tick+=(_,_)=>{
                if (done) return;
                if (Supervised() && !stop.WaitOne(0) && view.ReplacementTrayRunning && view.DesktopVisible)
                { beat.Set(); return; }
                emergency=supervisor.HasExited && !ending.WaitOne(0);
                done=true;
                timer.Stop();
                view.StopReplacementTray();
                view.Close();
                closed.TrySetResult();
            };
            view.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (!view.ReplacementActive || !view.DesktopVisible || !view.StartReplacementTray())
            { Trace("startup-check-failed"); app.Shutdown(33); return; }
            view.ShellShortcuts=true;
            timer.Start();
            ready.Set();
            beat.Set();
            Trace("ready");
            if (ShellTrial.Hosted) _=Exercise(view,leave);
            await closed.Task;
            done=true;
            timer.Stop();
            if (emergency)
            {
                Trace("supervisor-lost");
                try { ReplacementRules.Suspend(); } catch { }
                if (GetShellWindow()==0)
                {
                    using var shell=Process.Start(new ProcessStartInfo(Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe")) { UseShellExecute=false });
                }
            }
            app.Shutdown();
        }
        catch (Exception ex)
        {
            Trace("worker-failed "+ex.GetType().Name+" "+ex.TargetSite?.Name);
            app.Shutdown(34);
        }
    }

    internal static void Trace(string step)
    {
        if (!ShellTrial.Hosted) return;
        try { File.AppendAllText(Path.Combine(Path.GetTempPath(),"daybreak-guest.log"),step+Environment.NewLine); }
        catch (IOException) { }
    }

    private static async Task Exercise(ShellHome view, EventWaitHandle leave)
    {
        if (!ShellTrial.Hosted) return;
        string? mode=Environment.GetEnvironmentVariable("DAYBREAK_GUEST_TEST");
        try
        {
            if (mode=="exit") { Trace("worker-exit"); Environment.Exit(42); }
            if (mode=="stall") { Trace("worker-stall"); Thread.Sleep(30000); return; }
            if (mode is not ("apps" or "baseline")) return;
            Trace(await DaybreakMemory.CompareAsync());
            if (mode=="baseline") { view.RequestDesktopReturn();return; }
            await view.ExerciseDesktopAsync();
            Trace("start-files");
            await view.ExerciseInstalledAsync();
            Trace("installed-app");
            await view.ExerciseReplacementTrayAsync();
            Trace("tray-client");
            if (!view.ReplacementActive || !view.DesktopVisible || !view.ReplacementTrayRunning || GetShellWindow()!=0)
                throw new InvalidOperationException("Desktop lost.");
            Trace("success");
            view.RequestDesktopReturn();
        }
        catch (Exception ex)
        {
            Trace("fixture-failed "+ex.GetType().Name+" "+ex.TargetSite?.Name);
            if (ex is InvalidOperationException) Trace(ex.Message);
            leave.Set();
        }
    }
}

internal sealed partial class ShellHome
{
    internal bool DesktopVisible => IsVisible && WindowState!=WindowState.Minimized && _taskbar?.IsVisible==true;

    internal async Task ExerciseDesktopAsync()
    {
        if (!ShellTrial.Hosted || !ReplacementActive || !ShellShortcuts || !DesktopVisible ||
            !ReturnButton.IsVisible || Mode.Text!="Independent desktop") throw new InvalidOperationException("Shell controls.");
        // Wait for the display-change notifications from the outgoing desktop
        // and the first window enumeration before exercising the live bar.
        await Task.Delay(1200);
        await NativeTaskbar.VerifyAsync(_taskbar);
        ReplacementWorker.Trace("direct2d-ready");
        StartButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        await Task.Delay(250);
        if (_start?.IsOpen!=true || !StartPanel.IsVisible) throw new InvalidOperationException(
            $"Start menu open={_start?.IsOpen}, visible={StartPanel.IsVisible}, active={IsActive}.");
        LaunchShellChoice("files");
        await Task.Delay(400);
        if (Tool("files") is not FilesWindow { IsVisible:true } files) throw new InvalidOperationException("Files.");
        files.Close();
        OpenTool("briefing");
        if (Tool("briefing") is not BriefingWindow { IsVisible:true, Report.Selected:0 } empty ||
            !empty.Connect.IsVisible || empty.Mark.IsEnabled) throw new InvalidOperationException("Briefing onboarding.");
        empty.Close();
        ReplacementWorker.Trace("briefing-ready");
        OpenTool("tasks");
        if (Tool("tasks") is not TaskManagerWindow { IsVisible:true } tasks)
            throw new InvalidOperationException("Missing Task Manager.");
        await tasks.ExerciseResourcesAsync(readOnly:false);
        tasks.Close();
        ReplacementWorker.Trace("resources-ready");
        ReplacementWorker.Trace("search-ready " + await ExerciseNameSearchAsync());
        await DecisionExercise.Run(this);
        ReplacementWorker.Trace("decisions-ready");
    }
}
