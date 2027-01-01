using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Daybreak;

// Hosted-only acceptance exercise. The two destinations are regions of one
// physical work area. Every placement is restricted to our own test window.
internal static class ArrangeExercise
{
    internal static async Task Desktop(Window owner)
    {
        static bool Here() => ShellTrial.Hosted && TrialDesktop.On(TrialDesktop.Home) &&
            TrialDesktop.Active(TrialDesktop.Home);
        if (!Here() || !owner.Dispatcher.CheckAccess() || owner is not CommandBar { IsReserved: true, HasTaskbar: true })
            throw new InvalidOperationException("Arrangement check requires the hosted Command Centre desktop.");
        var timer = Stopwatch.StartNew();
        var area = CommandBar.TaskbarProbe.Work();
        var work = WorkspaceWindows.Screens().Single(s => s.Primary).Area;
        var display = WorkspaceWindows.Displays().Single(s => s.Primary).Area;
        if (work.Left != area.Left || work.Right != area.Right || work.Top != area.Top || work.Bottom != area.Bottom ||
            work.Right >= display.Right || work.Bottom >= display.Bottom || work.Width < 480 || work.Height < 240)
            throw new InvalidOperationException("The work area does not reflect the sidebar and taskbar.");

        var dpi = VisualTreeHelper.GetDpi(owner);
        var marker = new Button { Content = "Placement check", Width = 144, Height = 44 };
        var sample = new Window
        {
            Owner = owner, Title = "Daybreak · VM placement check", ShowInTaskbar = false, ShowActivated = false,
            Topmost = true, ResizeMode = ResizeMode.CanResize, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = (work.Left + work.Width * .25) / dpi.DpiScaleX, Top = (work.Top + work.Height * .25) / dpi.DpiScaleY,
            Width = work.Width * .5 / dpi.DpiScaleX, Height = work.Height * .5 / dpi.DpiScaleY, Content = marker
        };
        try
        {
            sample.Show();
            await Task.Delay(120);
            nint handle = new WindowInteropHelper(sample).Handle;
            bool Owns() => Here() && sample.IsLoaded && sample.Owner == owner && handle != 0 &&
                new WindowInteropHelper(sample).Handle == handle;
            if (WindowPlacement.Inspect(handle, Owns) is not { Resizable: true, State: "Normal" } original)
                throw new InvalidOperationException("Could not verify the resizable test window.");

            async Task Apply(string step, WorkspaceBounds target, string state = "Normal")
            {
                if (timer.ElapsedMilliseconds > 2350) throw new TimeoutException($"Placement check exceeded budget before {step}.");
                bool accepted = await WindowPlacement.ApplyAsync(handle, Owns, target, state);
                var pose = WindowPlacement.Inspect(handle, Owns);
                if (!accepted || pose == null || !WindowPlacement.Matches(pose, target, state) ||
                    sample.WindowState.ToString() != state || CommandBar.TaskbarProbe.Work() != area)
                    throw new InvalidOperationException($"Placement {step} expected {state} {target}, observed {pose}, WPF {sample.WindowState}.");
                if (state == "Normal" && (!GetWindowRect(handle, out var actual) ||
                    Math.Abs(actual.Left - target.Left) > 2 || Math.Abs(actual.Top - target.Top) > 2 ||
                    Math.Abs(actual.Right - target.Right) > 2 || Math.Abs(actual.Bottom - target.Bottom) > 2))
                    throw new InvalidOperationException($"Native rectangle mismatch at {step}.");
            }

            var left = SnapLayout.Target(work, SnapZone.Left);
            var right = SnapLayout.Target(work, SnapZone.Right);
            await Apply("left snap", left);
            var moved = SnapLayout.Move(left, left, right);
            if (moved != right || left.Right != right.Left || right.Right != work.Right)
                throw new InvalidOperationException("Two-region placement check failed.");
            var entry=ArrangeItem.Owned(sample,"Test window",Owns);
            using var session=new SnapSession(()=>[entry],WorkspaceWindows.Screens,_=>{});
            if(session.SaveGroup(1)!=1)throw new InvalidOperationException("Desk save failed.");
            await Apply("move across regions", moved);
            await Apply("minimise", moved, "Minimized");
            await Apply("restore", moved);
            await Apply("maximise", moved, "Maximized");
            await Apply("restore after maximising", moved);
            _=await session.Recall(1,false);
            if(entry.Inspect() is not {} recalled || !WindowPlacement.Matches(recalled,left,"Normal"))
                throw new InvalidOperationException("Desk recall failed.");
            await Apply("undo", original.Bounds);
            if (await WindowPlacement.ApplyAsync(handle, () => false, left, "Normal"))
                throw new InvalidOperationException("A revoked placement request succeeded.");
            while (Owns() && timer.ElapsedMilliseconds < 3600)
            {
                if (CommandBar.TaskbarProbe.Reachable(marker, sample)) return;
                await Task.Delay(45);
            }
            throw new InvalidOperationException("The test window was not reachable after undo.");
        }
        finally { sample.Close(); }
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out CommandBar.TaskbarProbe.Area area);
}
