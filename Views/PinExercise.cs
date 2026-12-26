using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class CommandBar
{
    // The hosted taskbar exercise already has a reserved bar with scanning
    // disabled. Give it one synthetic app. No real app or profile is opened.
    private void ExercisePins()
    {
        if (!ShellTrial.Hosted || _taskbar is not { } bar || _profile.ShowRunningApps)
            throw new InvalidOperationException("Expected isolated hosted taskbar.");
        string folder = Directory.CreateTempSubdirectory("Daybreak-pin-").FullName;
        var pin = new TaskbarPin(new string('A', 64), "Example", "app:" + new string('B', 64));
        var bounds = new WorkspaceBounds(0, 0, 400, 300);
        var window = new LiveWindow(1, 1, "Example", new(pin.Key, pin.Name, "example", "", "sample", bounds, bounds, "Normal"));
        SwitchGroup[] apps = [new(pin.Key, pin.Name, [window], false)];
        TaskbarPinController? controller = null;
        void Show()
        {
            bar.UpdateApps(true, apps, _ => new DrawingImage(), false, false, controller);
            bar.UpdateLayout();
        }
        void Click(string name, string label)
        {
            var button = TaskbarProbe.Find(bar, name);
            if (button?.ContextMenu?.Items[0] is not MenuItem item || !button.IsVisible ||
                !item.IsEnabled || item.Header as string != label)
                throw new InvalidOperationException("Taskbar pin command unavailable: " + label);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        try
        {
            controller = new TaskbarPinController(folder, Show, _ => true, _ => Task.FromResult<TaskbarPin?>(pin));
            Show();
            Click("Example · Switch to window", "Pin to taskbar");
            if (new TaskbarPins(folder).Find(pin.Key) != pin)
                throw new InvalidOperationException("Pin did not persist.");
            apps = [];
            Show();
            Click("Example · Pinned · Open or switch", "Unpin from taskbar");
            if (new TaskbarPins(folder).Items.Count != 0 || TaskbarProbe.Find(bar, "Example · Pinned · Open or switch") != null)
                throw new InvalidOperationException("Closed app remained pinned.");
        }
        finally
        {
            PresentRunningApps();
            File.Delete(Path.Combine(folder, TaskbarPins.FileName));
            Directory.Delete(folder);
        }
    }
}
