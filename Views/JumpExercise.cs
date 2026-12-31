using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class CommandBar
{
    // The disposable VM uses only synthetic window identities and supplied
    // destinations. No user jump list, actual launch or file activation.
    internal async Task ExerciseJumpLists()
    {
        if (!ShellTrial.Hosted || _taskbar is not { } bar || _profile.ShowRunningApps)
            throw new InvalidOperationException("Expected the isolated taskbar.");
        string folder = Directory.CreateTempSubdirectory("Daybreak-jump-").FullName;
        string key = new('A', 64);
        var area = new WorkspaceBounds(0, 0, 500, 400);
        LiveWindow Row(int n, string title) => new(n, 1, title,
            new(key, "Example", $"instance-{n}", "", $"monitor-{n}", area, area, "Normal"),
            AppUserModelId: "Example.Editor");
        var first = Row(1, "Example");
        var second = Row(2, "Design notes");
        var group = new SwitchGroup(key, "Example", [first, second], false);
        var result = new JumpDestinations("Recent", [new(@"C:\Example\Plans.txt", "Plans.txt", false, 1, DateTime.UtcNow)]);
        var pending = new TaskCompletionSource<JumpDestinations>(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0, switches = 0;
        bool privacy = false, enabled = true;
        var controller = new TaskbarPinController(folder, () => { }, _ => true)
        {
            Jumps = new(() => enabled, () => privacy, _ => group, row =>
            {
                if (row != second) throw new InvalidOperationException("Incorrect switch target.");
                switches++;
            }, (_, _, _, _) => { requests++; return pending.Task; })
        };
        ContextMenu? menu = null;
        try
        {
            bar.UpdateApps(true, [new SwitchGroup(key, "Example", [first], false)], _ => new DrawingImage(), false, false, controller);
            bar.UpdateLayout();
            var button = TaskbarProbe.Find(bar, "Example · Switch to window") ??
                throw new InvalidOperationException("No taskbar button.");
            menu = button.Menu()!;
            menu.PlacementTarget = button.Parent;
            menu.PlacementRectangle=button.Bounds;
            menu.Placement = PlacementMode.Top;
            MenuItem? Find(string name) => menu.Items.OfType<MenuItem>().FirstOrDefault(i => AutomationProperties.GetName(i) == name);
            menu.IsOpen = true;
            await Task.Delay(50);
            pending.SetResult(result);
            for (int pass = 0; pass < 20 && Find("Plans.txt") == null; pass++) await Task.Delay(25);
            var switchTo = Find("Design notes");
            if (menu.Items[0] != Find("Pin to taskbar") || Find("Plans.txt") == null || switchTo == null || requests != 1)
                throw new InvalidOperationException("Missing jump list commands.");
            switchTo.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            group = group with { Windows = [first, Row(3, "Design notes")] };
            switchTo.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (switches != 1) throw new InvalidOperationException("Stale jump list target.");
            controller.CloseJumpList();
            privacy = true;
            menu.IsOpen = true;
            await Task.Delay(60);
            if (requests != 1 || Find("Window 2") == null || Find("Plans.txt") != null || Find("Design notes") != null)
                throw new InvalidOperationException("Private jump list exposed a title or requested a destination.");
            controller.CloseJumpList();
            enabled = false;
            menu.IsOpen = true;
            await Task.Delay(60);
            if (menu.Items.Count != 1 || menu.Items[0] != Find("Pin to taskbar"))
                throw new InvalidOperationException("Disabling jump lists lost pinning.");
        }
        finally
        {
            if (menu != null) menu.IsOpen = false;
            controller.CloseJumpList();
            PresentRunningApps();
            Directory.Delete(folder);
        }
    }
}
