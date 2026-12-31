using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class CommandBar
{
    // Hosted VM only, on Explorer's desktop before the separate shell trial.
    // Isolate menu and preview tests from the timed reservation checks.
    // Shortcut input is confined to the guarded, disposable VM exercise.
    internal static async Task ExerciseTaskbar()
    {
        if (!ShellTrial.Hosted || !Application.Current.Dispatcher.CheckAccess() ||
            !TrialDesktop.On(TrialDesktop.Home) || !TrialDesktop.Active(TrialDesktop.Home) ||
            !TrialDesktop.ConsoleAvailable() || TrialDesktop.Explorer() == 0)
            throw new InvalidOperationException("Taskbar check requires the hosted Explorer desktop.");
        Theme.Apply("Harten");
        var before = TaskbarProbe.Work();
        var stopwatch = Stopwatch.StartNew();
        var profile = new Profile
        {
            CommandCentre = true, BarRight = true, BarAutoHide = false, ShowTaskbar = true,
            ShowRunningApps = false, WindowShortcut = false, ThemeName = "Harten"
        };
        var snapshot = new PulseSnapshot([], DateTimeOffset.UtcNow, null);
        var commands = new List<string>();
        var bar = new CommandBar(profile, snapshot, commands.Add);
        var stage = "initial registration";
        string? failure = null;
        bar.Failed += () => failure = "sidebar registration";
        bar.TaskbarFailed += () => failure = "bottom registration";

        async Task Settle(string label, Func<bool> ready, bool releasing = false)
        {
            stage = label;
            // Wait through two refresh intervals. A transient layout during
            // ABN_POSCHANGED or a single successful frame is insufficient.
            int stable = 0;
            for (int pass = 0; pass < 38 && (releasing || stopwatch.ElapsedMilliseconds < 10500); pass++)
            {
                await Task.Delay(70);
                if (!releasing && failure != null) throw new InvalidOperationException(failure);
                if (!TrialDesktop.Active(TrialDesktop.Home)) throw new InvalidOperationException("input desktop changed");
                stable = ready() ? stable + 1 : 0;
                if (stable == 4) return;
            }
            throw new TimeoutException($"Taskbar check {label} timed out. Before {before}, now {TaskbarProbe.Work()}, " +
                $"sidebar {TaskbarProbe.Geometry(bar)}, taskbar {TaskbarProbe.Geometry(bar._taskbar)}.");
        }

        try
        {
            var feed = new DaybreakNotifications { Quiet = true };
            bar.AttachTray(feed, value => feed.Quiet = value);
            bar.Start([]);
            await Settle("reserve right and bottom", () => TaskbarProbe.Placed(bar, before, true));
            await NativeTaskbar.VerifyAsync(bar._taskbar);
            stage = "Codex sidebar";
            const string selected = "00000000-0000-4000-8000-000000000104";
            var example = profile with { PulseThreads = [selected] };
            var data = new PulseSnapshot([
                new(selected, "Design review", "Waiting", "Example question", DateTimeOffset.UtcNow),
                new("00000000-0000-4000-8000-000000000105", "Unselected", "Active", "", DateTimeOffset.UtcNow)
            ], DateTimeOffset.UtcNow, null);
            bar.Update(example, data, [], DateTime.Now);
            await Task.Delay(150);
            if (TaskbarProbe.Find(bar, "Design review · Waiting") is not { } thread ||
                !TaskbarProbe.Reachable(thread, bar) || TaskbarProbe.Find(bar, "Unselected · Active") != null ||
                TaskbarProbe.Find(bar, "Open Daybreak Files") != null ||
                TaskbarProbe.Find(bar._taskbar!, "Show Windows On-Screen Keyboard") == null)
                throw new InvalidOperationException("Expected a private, scoped sidebar and a separate keyboard button.");
            bar.Update(example with { PulsePrivate = true }, data, [], DateTime.Now);
            if (thread.IsEnabled || TaskbarProbe.Find(bar, "Design review · Waiting") != null)
                throw new InvalidOperationException("A private thread was not retired.");
            bar.Update(profile, snapshot, [], DateTime.Now);
            DesktopTaskbar? startSource = null;
            bar.TaskbarStartRequested = source => { startSource = source; commands.Add("search"); };
            foreach (string name in new[] { "Daybreak Start", "Daybreak Files" })
            {
                stage = name;
                var button = TaskbarProbe.Find(bar._taskbar!, name);
                if (button == null || !TaskbarProbe.Reachable(button, bar._taskbar!))
                    throw new InvalidOperationException("button unavailable");
                button.Invoke();
                await bar.Dispatcher.InvokeAsync(() => { });
            }
            if (commands is not ["search", "daybreak-files"] || startSource == null || startSource != bar._taskbar)
                throw new InvalidOperationException("unexpected dispatch");

            // Exercise the launcher anchor without scanning apps or loading a user profile.
            stage = "Start menu position";
            var menu = new Window
            {
                WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual,
                ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false, Topmost = true
            };
            try
            {
                var launcher=new Launcher(profile,snapshot,_=>{}, "",()=>false);
                menu.Content=launcher.SampleStart();
                StartAnchor.Attach(menu, startSource);
                menu.Show();
                await Settle(stage, () => TaskbarProbe.Anchored(menu, startSource));
                stage="Win32 Start";
                await launcher.ExerciseStartAsync();
                launcher.Close();
            }
            finally { menu.Close(); }

            stage = "Command Centre tray";
            feed.Post("sample", "Workspace ready", "Switch to your workspace.", "switch-work");
            var bell = TaskbarProbe.Find(bar._taskbar!, "Notifications · 1 unread");
            if (bell == null || !TaskbarProbe.Reachable(bell, bar._taskbar!)) throw new InvalidOperationException("bell unavailable");
            bell.Invoke();
            await Task.Delay(200);
            if (bar._deskTray?.Panel is not { IsVisible: true, ShowingAlerts: true } panel ||
                !TaskbarProbe.Reachable(panel.ReadButton, panel)) throw new InvalidOperationException("notifications unavailable");
            // A newer completion replaces the previous one while the tray is open.
            // The unrelated workspace notification must survive resolution.
            var at = DateTimeOffset.UtcNow.AddMinutes(-8);
            feed.Observe(new([], at, null, false, 0), example);
            foreach (int minute in new[] { 0, 7, 8 })
            {
                var stamp = at.AddMinutes(minute);
                var report = new AgentEntry(selected, "Example", "Idle", "Ready", stamp) { Completed = true };
                feed.Observe(new([new(report, "Review")], stamp, null, false, 0), example);
                if (feed.Unread != 2 || panel.Alerts.Children.Count != 2 || panel.Count.Text != "2")
                    throw new InvalidOperationException("Superseded attention notifications are still visible.");
            }
            feed.Observe(new([], at.AddMinutes(8), null, false, 0), example);
            if (feed.Items is not [{ Key: "sample", Read: false }] || panel.Alerts.Children.Count != 1 || panel.Count.Text != "1")
                throw new InvalidOperationException("Resolving attention changed unrelated notifications.");
            panel.ReadButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            panel.SystemPage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (feed.Unread != 0 || panel.ShowingAlerts || panel.ExplorerLinks.Visibility != Visibility.Visible)
                throw new InvalidOperationException("read state or tray unavailable");
            panel.DismissButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (bar._deskTray.Visible) throw new InvalidOperationException("panel still open");

            var previous = bar._taskbar!;
            stage = "hide taskbar";
            bar.Update(profile with { ShowTaskbar = false }, snapshot, [], DateTime.Now);
            await Settle(stage, () => !previous.IsVisible && !previous.Reserved && TaskbarProbe.Placed(bar, before, false));
            stage = "restore taskbar";
            bar.Update(profile, snapshot, [], DateTime.Now);
            await Settle(stage, () => bar._taskbar != previous && TaskbarProbe.Placed(bar, before, true));
            stage = "taskbar auto-hide menu";
            var toggle = bar._taskbar!.ContextMenu!.Items.OfType<MenuItem>().Single(i =>
                Equals(i.Header, TaskbarReveal.MenuLabel));
            if (!toggle.IsCheckable || toggle.IsChecked != DesktopPreferences.Current.BarAutoHide)
                throw new InvalidOperationException("Taskbar auto-hide state is incorrect.");
            commands.Clear();
            toggle.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await bar.Dispatcher.InvokeAsync(() => { });
            if (commands is not ["toggle-taskbar-auto-hide"] || !bar.HasTaskbar || bar.AutoHide)
                throw new InvalidOperationException("Taskbar auto-hide changed a different control.");
            // Input and persistence have their own checks outside the timed
            // work-area reservation tests.
            stage = "pin and reorder apps";
            await bar.ExercisePins();
            stage = "arrange windows";
            await ArrangeExercise.Desktop(bar);
            stage = "app previews";
            await bar.ExercisePreviews();
            stage = "jump lists";
            await bar.ExerciseJumpLists();
            stage = "Daybreak only";
            await bar.ExerciseOnly();
        }
        catch (Exception e)
        {
            throw new InvalidOperationException($"Taskbar check failed at {stage}: {e.Message}", e);
        }
        finally
        {
            var bottom = bar._taskbar;
            bar.Release();
            await Settle("restore original work area", () => !bar.IsReserved && !bar.HasTaskbar &&
                !bar.IsVisible && bottom?.Reserved != true && bottom?.IsVisible != true &&
                TaskbarProbe.Work() == before, releasing: true);
        }

        // Changing the edge should move the agent shortcuts and the hover
        // target together. An auto-hidden sidebar never reserves a column.
        bar = new CommandBar(profile with { BarRight = false, BarAutoHide = true }, snapshot, commands.Add);
        stopwatch.Restart();
        bar.Failed += () => failure = "left sidebar registration";
        bar.TaskbarFailed += () => failure = "bottom registration with left sidebar";
        try
        {
            bar.Start([]);
            await Settle("left reveal strip", () => bar.CodexMode && TaskbarProbe.LeftRail(bar, false));
            bar.Reveal(true);
            await Settle("left Codex sidebar", () => TaskbarProbe.LeftRail(bar, true) &&
                bar._codexRail != null && TaskbarProbe.Reachable(bar._codexRail.PulseButton, bar) &&
                TaskbarProbe.Find(bar._taskbar!, "Show Windows On-Screen Keyboard") != null);
            bar.Reveal(false);
            await Settle("left retraction", () => TaskbarProbe.LeftRail(bar, false));
        }
        finally
        {
            bar.Release();
            await Settle("release left sidebar", () => !bar.HasTaskbar && !bar.IsVisible &&
                TaskbarProbe.Work() == before, releasing: true);
        }
    }

    internal static class TaskbarProbe
    {
        [StructLayout(LayoutKind.Sequential)]
        internal readonly record struct Area(int Left, int Top, int Right, int Bottom);
        [StructLayout(LayoutKind.Sequential)]
        private readonly record struct Pixel(int X, int Y);

        internal static Area Work() => SystemParametersInfoW(0x30, 0, out var area, 0) ? area :
            throw new InvalidOperationException("Could not read the Windows work area.");

        internal static bool Anchored(Window menu, DesktopTaskbar bar)
        {
            nint hwnd = new WindowInteropHelper(menu).Handle;
            if (!GetWindowRect(hwnd, out var bounds) ||
                !GetWindowRect(new WindowInteropHelper(bar).Handle, out var strip)) return false;
            var button = bar.StartButton.PointToScreen(new Point());
            var work = Work();
            double gap = 8 * GetDpiForWindow(hwnd) / 96d;
            return bounds.Left >= work.Left && bounds.Top >= work.Top && bounds.Right <= work.Right &&
                Math.Abs(bounds.Left - button.X) <= 2 && Math.Abs(strip.Top - bounds.Bottom - gap) <= 2;
        }

        internal static string Geometry(Window? window) => window?.IsVisible == true &&
            GetWindowRect(new WindowInteropHelper(window).Handle, out var area) ? area.ToString() : "not visible";

        internal static int Bottom(Window window) =>
            GetWindowRect(new WindowInteropHelper(window).Handle, out var rect) ? rect.Bottom :
                throw new InvalidOperationException("Missing window during work-area check.");

        internal static bool LeftRail(CommandBar bar, bool open)
        {
            nint hwnd = new WindowInteropHelper(bar).Handle;
            var work = Work();
            int width = (int)Math.Round((open ? BarWidth : 4) * GetDpiForWindow(hwnd) / 96d);
            return bar.IsVisible && !bar.Right && bar.AutoHide && bar.HasTaskbar &&
                GetWindowRect(hwnd, out var bounds) && bounds.Left == work.Left && bounds.Right == work.Left + width &&
                bounds.Top == work.Top && bounds.Bottom == work.Bottom;
        }

        internal static bool Placed(CommandBar bar, Area before, bool both)
        {
            if (!bar.IsReserved || !bar.IsVisible || bar.HasTaskbar != both || bar._windows != null ||
                bar._switchKeyRegistered || bar._capturing) return false;
            nint handle = new WindowInteropHelper(bar).Handle;
            double scale = GetDpiForWindow(handle) / 96d;
            var work = Work();
            var expected = before with
            {
                Right = before.Right - (int)Math.Round(BarWidth * scale),
                Bottom = before.Bottom - (both ? (int)Math.Round(DesktopTaskbar.HeightDip * scale) : 0)
            };
            if (scale <= 0 || work != expected || !GetWindowRect(handle, out var rail) ||
                rail.Right != before.Right || rail.Left != work.Right || rail.Top != before.Top ||
                rail.Bottom < work.Bottom || bar.CodexMode != both)
                return false;
            var start = Find(bar, "Daybreak Start");
            if (both && (start != null || bar._codexRail == null || !Reachable(bar._codexRail.PulseButton, bar))) return false;
            if (!both && (start == null || !Reachable(start, bar))) return false;
            if (!both) return bar._taskbar == null;
            if (bar._taskbar is not { IsVisible: true } taskbar ||
                !GetWindowRect(new WindowInteropHelper(taskbar).Handle, out var strip)) return false;
            return strip.Top == work.Bottom && strip.Bottom <= before.Bottom && strip.Bottom >= before.Bottom - 2 &&
                strip.Left == work.Left && strip.Right == work.Right && rail.Bottom == strip.Bottom &&
                GetAncestor(WindowFromPoint(new Pixel(rail.Right - 3, strip.Bottom - 3)), 2) == handle &&
                (strip.Right <= rail.Left || rail.Bottom <= strip.Top) &&
                Find(taskbar, "Daybreak Start") is { } logo && Reachable(logo, taskbar) &&
                Find(taskbar, "Daybreak Files") is { } files && Reachable(files, taskbar);
        }

        internal static BarItem? Find(DesktopTaskbar bar,string name)=>bar.Surface.Find(name);

        internal static bool Reachable(BarItem item,Window window)
        {
            if(item.Parent is not {} surface || !item.IsEnabled || !item.IsVisible || item.ActualWidth<32 ||
                item.ActualHeight<32 || Window.GetWindow(surface)!=window)return false;
            var point=item.PointToScreen(new Point(item.ActualWidth/2,item.ActualHeight/2));
            return GetAncestor(WindowFromPoint(new Pixel((int)point.X,(int)point.Y)),2)==new WindowInteropHelper(window).Handle &&
                surface.At(surface.PointFromScreen(point))==item;
        }

        internal static Button? Find(DependencyObject node, string name)
        {
            if (node is Button button && AutomationProperties.GetName(button) == name) return button;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                if (Find(VisualTreeHelper.GetChild(node, i), name) is { } child) return child;
            return null;
        }

        // Simulate another window displacing the auto-hide strip. Require
        // real mouse hit testing before moving the guest pointer to the edge.
        internal static async Task HoverDisplacedStrip(DesktopTaskbar bar, Func<string, Func<bool>, Task> waitFor)
        {
            var hwnd = new WindowInteropHelper(bar).Handle;
            bool Safe() => ShellTrial.Hosted && TrialDesktop.ConsoleAvailable() &&
                bar.IsVisible && bar.Reserved && TestOwner(hwnd, out int pid) != 0 && pid == Environment.ProcessId;
            if (!Safe() || !GetWindowRect(hwnd, out var strip) || strip.Bottom - strip.Top > 16)
                throw new InvalidOperationException("No collapsed test strip.");
            int x = (strip.Left + strip.Right) / 2;
            var edge = new Pixel(x, strip.Bottom - 1);
            if (!SetTestCursor(x, strip.Top - 140) || !SetWindowPos(hwnd, -2, 0, 0, 0, 0, 0x213))
                throw new InvalidOperationException("Cannot displace test strip.");
            try
            {
                await waitFor("strip above maximised app", () => Safe() &&
                    (GetWindowLongW(hwnd, -20) & 8) != 0 && GetAncestor(WindowFromPoint(edge), 2) == hwnd);
            }
            catch (InvalidOperationException ex)
            {
                var result = SHQueryUserNotificationState(out int state);
                throw new InvalidOperationException($"{ex.Message} Desktop {result}/{state}, safe={Safe()}, " +
                    $"style={GetWindowLongW(hwnd,-20):X}, edge {edge}, strip {Geometry(bar)}, " +
                    $"hit={GetAncestor(WindowFromPoint(edge),2)==hwnd}.");
            }
            nint active = WorkspaceWindows.Foreground;
            if (!Safe() || !SetTestCursor(edge.X, edge.Y))
                throw new InvalidOperationException("Could not hover over the guest taskbar.");
            await waitFor("hover without a click", () => bar.StartButton.IsVisible && Reachable(bar.StartButton, bar));
            if (WorkspaceWindows.Foreground != active)
                throw new InvalidOperationException("Hover changed the foreground window.");
        }

        [DllImport("user32.dll", ExactSpelling = true)] private static extern uint GetWindowLongW(nint hwnd, int index);
        [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);

        internal static bool Reachable(Button button, Window window)
        {
            if (!button.IsEnabled || !button.IsVisible || button.ActualWidth < 32 || button.ActualHeight < 32) return false;
            var point = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
            var native = WindowFromPoint(new Pixel((int)point.X, (int)point.Y));
            if (GetAncestor(native, 2) != new WindowInteropHelper(window).Handle) return false;
            return VisualTreeHelper.HitTest(window, window.PointFromScreen(point))?.VisualHit is { } hit &&
                (hit == button || button.IsAncestorOf(hit));
        }

        // The two desktop fixtures exercise WM_MOUSEACTIVATE with real mouse
        // input. Never click if the fixture, button or desktop has changed.
        internal static bool ClickGuestButton(BarItem button, Window bar, Func<bool> stillValid)
        {
            bool Safe() => ShellTrial.Hosted && TrialDesktop.On(TrialDesktop.Home) &&
                TrialDesktop.Active(TrialDesktop.Home) && bar.IsVisible && button.Parent is {} && Window.GetWindow(button.Parent) == bar &&
                TestOwner(new WindowInteropHelper(bar).Handle, out int pid) != 0 && pid == Environment.ProcessId &&
                stillValid() && Reachable(button, bar);
            if (!Safe()) return false;
            var centre = new Point(button.ActualWidth / 2, button.ActualHeight / 2);
            var point = button.PointToScreen(centre);
            return SetTestCursor((int)point.X, (int)point.Y) && Safe() && button.PointToScreen(centre) == point &&
                SendTestInput(2, [new() { MouseFlags = 2 }, new() { MouseFlags = 4 }], Marshal.SizeOf<TestKey>()) == 2;
        }

        internal static async Task DragGuestButtonAsync(BarItem source, BarItem target, Window bar,
            Func<bool> stillValid, Action? beforeRelease = null)
        {
            static bool Guest() => ShellTrial.Hosted && TrialDesktop.ConsoleAvailable();
            if (!Guest() || !bar.Dispatcher.CheckAccess() || source == target)
                throw new InvalidOperationException("Expected two buttons on a hosted taskbar.");
            nint hwnd = new WindowInteropHelper(bar).Handle;
            bool Safe() => Guest() && bar.IsVisible && source.Parent is {} && Window.GetWindow(source.Parent) == bar &&
                target.Parent is {} && Window.GetWindow(target.Parent) == bar && TestOwner(hwnd, out int pid) != 0 &&
                pid == Environment.ProcessId && stillValid();
            static Point At(BarItem b, double fraction) =>
                b.PointToScreen(new Point(b.ActualWidth * fraction, b.ActualHeight / 2));
            static bool Mouse(uint flags) =>
                SendTestInput(1, [new() { MouseFlags = flags }], Marshal.SizeOf<TestKey>()) == 1;
            void Move(Point point)
            {
                var pixel = new Pixel((int)point.X, (int)point.Y);
                if (!Safe() || GetAncestor(WindowFromPoint(pixel), 2) != hwnd || !SetTestCursor(pixel.X, pixel.Y))
                    throw new InvalidOperationException("The taskbar drag left its guest surface.");
            }
            if (!Safe() || !Reachable(source, bar) || !Reachable(target, bar))
                throw new InvalidOperationException("Guest drag buttons are not reachable.");
            var start = At(source, .5);
            var end = At(target, At(target, .5).X > start.X ? .75 : .25);
            Move(start);
            await Task.Delay(50);
            if (!Safe() || !Reachable(source, bar) || At(source, .5) != start || !Mouse(2))
                throw new InvalidOperationException("Could not press the guest app button.");
            try
            {
                // Pump input on each move so WPF observes a held drag, not a click.
                await Task.Delay(50);
                Move(start + (end - start) * .45);
                await Task.Delay(50);
                Move(end);
                await Task.Delay(65);
                if (!Safe()) throw new InvalidOperationException("Guest buttons changed before drop.");
                beforeRelease?.Invoke();
            }
            finally
            {
                if (!Guest() || !Mouse(4)) throw new InvalidOperationException("Could not release the guest drag.");
            }
            await Task.Delay(80);
        }

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool SystemParametersInfoW(uint action, uint param, out Area area, uint flags);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Area area);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
        [DllImport("user32.dll")] private static extern nint WindowFromPoint(Pixel point);
    }
}
