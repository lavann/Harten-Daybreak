using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Daybreak;

// This exercise runs only on the interactive desktop of the disposable CI VM.
// A real Shell_NotifyIcon client and the packaged recovery process use the
// same window messages as normal desktop apps. No live profile is loaded.
internal sealed partial class CommandBar
{
    [DllImport("user32.dll", EntryPoint = "IsWindowVisible")]
    private static extern bool NativeVisible(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint FindWindowW(string name, string? title);
    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
    private static extern uint TestOwner(nint hwnd, out int process);
    private static bool HostsTray(int pid) => TestOwner(FindWindowW("Shell_TrayWnd", null), out int process) != 0 && process == pid;

    internal static string RecoveryMeasurements { get; private set; } = "";
    private async Task ExerciseOnly()
    {
        if (!ShellTrial.Hosted || _deskTray == null || !HasTaskbar) throw new InvalidOperationException("VM taskbar missing.");
        var windows = new WindowsTaskbar();
        var original = windows.ReadAutoHide();
        nint explorer = WindowsTaskbar.ShellTaskbar();
        if (original == null || explorer == 0 || !NativeVisible(explorer)) throw new InvalidOperationException("Explorer unavailable.");

        if (NativeFileSearch.Required)
        {
            using var reference = TaskbarGuard.Start(ReplacementBars(), out var firstError,managedReference:true)
                ?? throw new InvalidOperationException(firstError);
            RecoveryMeasurements=await DaybreakMemory.CompareAsync();
            if (reference.Stop()!=null || !NativeVisible(explorer) || windows.ReadAutoHide()!=original)
                throw new InvalidOperationException("Managed reference did not release the taskbar.");
            await Task.Delay(400);
        }
        using var guard = TaskbarGuard.Start(ReplacementBars(), out var error) ?? throw new InvalidOperationException(error);
        if(NativeFileSearch.Required)
        {
            if(!guard.Native)throw new InvalidOperationException("Missing embedded Rust recovery process.");
            RecoveryMeasurements+=Environment.NewLine+await DaybreakMemory.CompareAsync();
        }
        using var host = NativeTrayHost.Start(() => guard.Releasing) ?? throw new InvalidOperationException("Tray host unavailable.");
        SetNativeTray(host);
        async Task WaitFor(string step, Func<bool> test)
        {
            for (int n = 0; n < 65; n++)
            {
                if (!guard.Pulse(ReplacementBars()) || !host.Running) break;
                if (test()) return;
                await Task.Delay(60);
            }
            throw new InvalidOperationException($"Daybreak only failed at {step}. Tray active {host.Running}, " +
                $"registered {host.Snapshot().Length}, packet {host.LastPacketSize}, recovering {guard.Releasing}, reserved {HasTaskbar}, " +
                $"native visible={NativeVisible(explorer)}, auto={windows.ReadAutoHide()}, bar={_taskbar?.IsVisible}, rail={IsReserved}, " +
                $"order={HostsTray(Environment.ProcessId)}, {host.OrderStatus}, sample {host.SampleResult}.");
        }
        try
        {
            await Task.Delay(1250);
            await WaitFor("hidden Explorer bar", () => !NativeVisible(explorer) &&
                _taskbar is { Reserved: true, IsVisible: true } && IsReserved);
            await WaitFor("notification area order", () => HostsTray(Environment.ProcessId));
            await WaitFor("Explorer preference", () => windows.ReadAutoHide() == true);
            await ExerciseTaskbarResize(WaitFor);
            // Closing the maximised fixture activates another window. Require
            // stable ownership again before launching the separate tray client.
            int stable = 0;
            await WaitFor("tray after closing maximised app", () =>
            {
                stable = HostsTray(Environment.ProcessId) ? stable + 1 : 0;
                return stable >= 6;
            });
            await ExerciseTrayClient(_deskTray, host, WaitFor);
            await ExerciseDesktopKeys(guard, host);
            guard.SimulateDisconnect();
            for (int n = 0; n < 100 && !guard.Exited; n++) await Task.Delay(80);
            if (!guard.Exited || host.Running || !NativeVisible(explorer) || windows.ReadAutoHide() != original)
                throw new InvalidOperationException("Missing UI heartbeat did not restore Explorer and its original preference.");
        }
        finally { SetNativeTray(null); }
    }

    // A visually collapsed bar alone does not prove that Explorer gave
    // maximised apps their space back. Check a real window across both toggles.
    private async Task ExerciseTaskbarResize(Func<string, Func<bool>, Task> waitFor)
    {
        var bar = _taskbar ?? throw new InvalidOperationException("No taskbar.");
        var saved = DesktopPreferences.Current;
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(bar).DpiScaleY;
        int screen = (int)Math.Round(SystemParameters.PrimaryScreenHeight * scale);
        int fixedHeight = (int)Math.Round(DesktopTaskbar.HeightDip * scale);
        int gain = fixedHeight - (int)Math.Round(TaskbarStyle.Grip * scale);
        await waitFor("no old Windows taskbar reservation", () =>
            Math.Abs(screen - fixedHeight - TaskbarProbe.Work().Bottom) <= TaskbarClearance.RevealEdge);
        var app = new Window { Title = "Layout check", ShowInTaskbar = false, WindowState = WindowState.Maximized };
        try
        {
            app.Show();
            await Task.Delay(200);
            var before = TaskbarProbe.Work();
            int bottom = TaskbarProbe.Bottom(app);
            bool Aligned(int expected) => Math.Abs(TaskbarProbe.Work().Bottom - before.Bottom - expected) <= 2 &&
                Math.Abs(TaskbarProbe.Bottom(app) - bottom - expected) <= 2 && app.WindowState == WindowState.Maximized;
            async Task Verify(string stage, int delta)
            {
                try { await waitFor(stage, () => Aligned(delta) && HostsTray(Environment.ProcessId)); }
                catch (InvalidOperationException ex)
                {
                    throw new InvalidOperationException($"{ex.Message} Expected change {delta}, " +
                        $"desktop {before.Bottom} to {TaskbarProbe.Work().Bottom}, window {bottom} to {TaskbarProbe.Bottom(app)}.");
                }
            }
            DesktopPreferences.Current = saved with { BarAutoHide = true };
            ApplyTaskbarStyle();
            bar.ExerciseReveal(false);
            if(NativeTaskbar.Find(bar) is not {Active:false,Bitmaps:0})
                throw new InvalidOperationException("Hidden taskbar retained its native buffers.");
            await Verify("maximised window fills released taskbar area", gain);
            var expanded = TaskbarProbe.Work();
            int maxBottom = TaskbarProbe.Bottom(app);
            await TaskbarProbe.HoverDisplacedStrip(bar, waitFor);
            await waitFor("native reveal after auto-hide",()=>NativeTaskbar.Find(bar)?.Active==true);
            for (int i = 0; i < 5; i++)
            {
                await Task.Delay(50);
                if (TaskbarProbe.Work() != expanded || TaskbarProbe.Bottom(app) != maxBottom ||
                    !Aligned(gain) || !bar.StartButton.IsVisible)
                    throw new InvalidOperationException($"Hover changed layout. Work {expanded} to {TaskbarProbe.Work()}, " +
                        $"window {maxBottom} to {TaskbarProbe.Bottom(app)}, Start visible {bar.StartButton.IsVisible}.");
            }
            await waitFor("tray after hover", () => HostsTray(Environment.ProcessId) && TaskbarProbe.Work() == expanded &&
                TaskbarProbe.Bottom(app) == maxBottom);
            if (!TrialDesktop.ConsoleAvailable() || !SetTestCursor(expanded.Left + 50, expanded.Top + 80))
                throw new InvalidOperationException("Could not leave the guest taskbar.");
            await waitFor("retract after hover", () => !bar.StartButton.IsVisible && TaskbarProbe.Work() == expanded);
            DesktopPreferences.Current = saved;
            ApplyTaskbarStyle();
            await Verify("maximised window clears fixed taskbar", 0);
        }
        finally
        {
            DesktopPreferences.Current = saved;
            ApplyTaskbarStyle();
            app.Close();
        }
    }

    internal static async Task ExerciseTrayClient(TraySession session, NativeTrayHost host,
        Func<string, Func<bool>, Task> waitFor)
    {
        if (!ShellTrial.Hosted || !HostsTray(Environment.ProcessId) || session.NativeIcons != host)
            throw new InvalidOperationException("Expected a hosted tray.");
        string id = Guid.NewGuid().ToString("N");
        using var remove = TestSignal(id, "remove");
        try
        {
            using var change = TestSignal(id, "change");
            using var clicked = TestSignal(id, "left");
            using var menu = TestSignal(id, "right");
            using var notice = TestSignal(id, "notice");
            using var client = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                ArgumentList = { "--shell-vm-tray", id, Environment.ProcessId.ToString() }
            }) ?? throw new InvalidOperationException("No tray client.");
            TrayApp? Sample(string name)
            {
                if (client.HasExited && !remove.WaitOne(0)) throw new InvalidOperationException($"Tray client exited {client.ExitCode}.");
                return host.Snapshot().FirstOrDefault(a => a.Process == client.Id && a.Name == name);
            }
            await waitFor("registration", () => Sample("Daybreak sample") != null);
            await waitFor("icon image", () => Sample("Daybreak sample")?.Image != null);
            change.Set();
            await waitFor("modification", () => Sample("Daybreak updated") != null && Sample("Daybreak sample") == null);
            session.Toggle(false);
            await waitFor("tray panel", () => session.Panel is { IsVisible: true } p &&
                p.ExplorerLinks.Visibility == Visibility.Collapsed &&
                p.RestoreTaskbar.IsVisible == !session.Shell &&
                p.HostedIcons.Children.OfType<Button>().Any(b => AutomationProperties.GetName(b) == "Daybreak updated"));
            var button = session.Panel!.HostedIcons.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Daybreak updated");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await waitFor("icon click", () => clicked.WaitOne(0));
            var app = Sample("Daybreak updated")!;
            if (!host.Invoke(app, 20, 20, menu: true)) throw new InvalidOperationException("No tray context callback.");
            await waitFor("icon context menu", () => menu.WaitOne(0));
            if (session.Shell)
            {
                notice.Set();
                await waitFor("legacy tray notification", () => session.Feed.Items.Any(n =>
                    n.Key == "tray-activity" && n.Action == "controls" && !n.Message.Contains("Example message")));
                session.Panel!.ReloadIcons.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await waitFor("tray refresh", () => Sample("Daybreak updated") is { } fresh &&
                    fresh.Registration != app.Registration);
                if (host.Invoke(app, 20, 20, false)) throw new InvalidOperationException("Replaced icon still worked.");
                app = Sample("Daybreak updated")!;
            }
            remove.Set();
            await waitFor("icon removal", () => Sample("Daybreak updated") == null);
            await client.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
            if (client.ExitCode != 0) throw new InvalidOperationException("Tray client failed to exit.");
            if (host.Invoke(app, 20, 20, false)) throw new InvalidOperationException("Stale tray target.");
        }
        finally { remove.Set(); session.Close(); }
    }

    private static EventWaitHandle TestSignal(string id, string name) =>
        new(false, EventResetMode.ManualReset, $@"Local\Harten.Daybreak.Tray.{id}.{name}");

    // An independent test app exercises actual cross-process notifications.
    internal static async void TestTrayClient(Application app, string id, string parent)
    {
        if (!ShellTrial.Hosted || !Guid.TryParseExact(id, "N", out _) || !int.TryParse(parent, out var pid) ||
            !TaskbarGuardWindows.IsParent(pid)) { app.Shutdown(70); return; }
        try
        {
            using var owner = Process.GetProcessById(pid);
            if (owner.MainModule?.FileName != Environment.ProcessPath) { app.Shutdown(71); return; }
            using var change = TestSignal(id, "change");
            using var clicked = TestSignal(id, "left");
            using var menu = TestSignal(id, "right");
            using var remove = TestSignal(id, "remove");
            using var notice = TestSignal(id, "notice");
            using var resource = Application.GetResourceStream(new Uri("Assets/Daybreak.ico", UriKind.Relative)).Stream;
            using var image = new System.Drawing.Icon(resource, 32, 32);
            using var icon = new Forms.NotifyIcon { Icon = image, Text = "Daybreak sample" };
            icon.MouseUp += (_, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left) clicked.Set();
                if (e.Button == Forms.MouseButtons.Right) menu.Set();
            };
            // Check the taskbar registered on this client's desktop, then let
            // the real Shell_NotifyIcon implementation choose its own target.
            if (!HostsTray(pid)) { app.Shutdown(74); return; }
            icon.Visible = true;
            for (int n = 0; n < 360 && !owner.HasExited && !remove.WaitOne(0); n++)
            {
                if (change.WaitOne(0)) icon.Text = "Daybreak updated";
                if (notice.WaitOne(0))
                {
                    notice.Reset();
                    icon.ShowBalloonTip(1000, "Example", "Example message", Forms.ToolTipIcon.Info);
                }
                await Task.Delay(50);
            }
            icon.Visible = false;
            app.Shutdown(remove.WaitOne(0) ? 0 : 72);
        }
        catch (Exception) { app.Shutdown(73); }
    }

    internal static async Task VerifyGuardCrash()
    {
        if (!ShellTrial.Hosted || Environment.ProcessPath is not { } path || TaskbarGuard.RecoveryPending)
            throw new InvalidOperationException("Expected a clean VM.");
        nint original = WindowsTaskbar.ShellTaskbar();
        var windows = new WindowsTaskbar();
        bool? automatic = windows.ReadAutoHide();
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true,
            ArgumentList = { "--shell-vm-owner", Environment.ProcessId.ToString() }
        };
        using var owner = Process.Start(start) ?? throw new InvalidOperationException("No disposable owner.");
        await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(22));
        if (owner.ExitCode != 53 || !TaskbarGuard.RecoveryPending)
        {
            string stage = owner.ExitCode switch
            {
                54 => "guard startup", 55 => "tray startup", 56 => "collapsed strip",
                57 => "revealed work area", _ => "owner startup or recovery marker"
            };
            throw new InvalidOperationException($"The recovery exercise did not reach simulated owner loss ({owner.ExitCode}, {stage}).");
        }
        for (int n = 0; n < 100; n++)
        {
            await Task.Delay(80);
            if (original != 0 && NativeVisible(original) && WindowsTaskbar.ShellTaskbar() == original &&
                automatic.HasValue && windows.ReadAutoHide() == automatic && TaskbarGuard.AcknowledgeRecovery()) return;
        }
        throw new InvalidOperationException("Explorer did not recover after losing the Daybreak process.");
    }

    internal static async void GuardCrashOwner(Application app, string parent)
    {
        if (!ShellTrial.Hosted || !int.TryParse(parent, out int pid) || pid <= 0 || pid == Environment.ProcessId ||
            !TrialDesktop.Active(TrialDesktop.Home)) { app.Shutdown(50); return; }
        int failure = 52;
        try
        {
            using var supervisor = Process.GetProcessById(pid);
            if (supervisor.MainModule?.FileName != Environment.ProcessPath) { app.Shutdown(51); return; }
            Theme.Apply("Harten");
            // This dedicated child owns no settings. Test guard checks while
            // collapsed, on reveal and when the owner exits with the strip up.
            DesktopPreferences.Current = new() { BarTop = true, BarSize = "Compact", BarAutoHide = true };
            var bar = new DesktopTaskbar();
            bar.Start();
            await Task.Delay(250);
            failure = 54;
            using var guard = TaskbarGuard.Start([new WindowInteropHelper(bar).Handle], out _) ??
                throw new InvalidOperationException("No guard.");
            failure = 55;
            using var tray = NativeTrayHost.Start(() => guard.Releasing) ?? throw new InvalidOperationException("No tray.");
            failure = 56;
            bar.ExerciseReveal(false);
            await Task.Delay(450);
            if (NativeVisible(WindowsTaskbar.ShellTaskbar()) || !tray.Running || !bar.Reserved || guard.Releasing ||
                bar.StartButton.IsVisible || bar.ActualHeight is < 4 or > 10)
                throw new InvalidOperationException("Expected a functioning replacement.");
            failure = 57;
            var reserve = TaskbarProbe.Work();
            bar.ExerciseReveal(true);
            for (int i = 0; i < 12 && !TaskbarProbe.Reachable(bar.StartButton, bar); i++) await Task.Delay(40);
            if (TaskbarProbe.Work() != reserve || !bar.AtTop || !TaskbarProbe.Reachable(bar.StartButton, bar) ||
                guard.Releasing) throw new InvalidOperationException("The taskbar did not reveal over the same work area.");
            bar.ExerciseReveal(false);
            // Deliberately bypass WPF shutdown and all using/finally cleanup in
            // this expendable child. Only the out-of-process guard can recover.
            Environment.Exit(53);
        }
        catch (Exception) { app.Shutdown(failure); }
    }
}
