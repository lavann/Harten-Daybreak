using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class CommandBar
{
    // The hosted taskbar exercise already has a reserved bar with scanning
    // disabled. Use synthetic pins and running windows only.
    private async Task ExercisePins()
    {
        if (!ShellTrial.Hosted || _taskbar is not { } bar || _profile.ShowRunningApps)
            throw new InvalidOperationException("Expected isolated hosted taskbar.");
        string folder = Directory.CreateTempSubdirectory("Daybreak-pin-").FullName;
        var pin = new TaskbarPin(new string('A', 64), "Example", "app:" + new string('B', 64));
        var bounds = new WorkspaceBounds(0, 0, 400, 300);
        var second = new TaskbarPin(new string('C', 64), "Sketch", "app:" + new string('D', 64));
        SwitchGroup Running(TaskbarPin app, int handle) => new(app.Key, app.Name,
            [new LiveWindow(handle, 1, app.Name, new(app.Key, app.Name, app.Name, "", "sample", bounds, bounds, "Normal"))], false);
        var sketch = Running(second, 2);
        SwitchGroup[] apps = [Running(pin, 1), sketch];
        const string closed = "Example · Pinned · Open or switch", live = "Sketch · Switch to window";
        int clicks = 0;
        TaskbarPinController? controller = null;
        void Show()
        {
            controller!.Store.Reconcile(apps.Select(g => g.Key));
            bar.UpdateApps(true, apps, _ => new DrawingImage(), false, false, controller);
            bar.UpdateLayout();
        }
        Button Find(string name) => TaskbarProbe.Find(bar, name) ??
            throw new InvalidOperationException("Missing guest button: " + name);
        void CheckOrder(bool closedFirst, params TaskbarPin[] saved)
        {
            void Check()
            {
                if (clicks != 0 || (Find(closed).PointToScreen(default).X < Find(live).PointToScreen(default).X) != closedFirst ||
                    !new TaskbarPins(folder).Items.SequenceEqual(saved))
                    throw new InvalidOperationException($"Wrong app order or click during drag. Expected {saved.Length} pins, closed first={closedFirst}, clicks={clicks}.");
            }
            Check();
            Show(); // A fresh scan in the original order must not undo the drop.
            Check();
        }
        async Task Drag(string source, string target, Action? retire = null)
        {
            var button = Find(source);
            var other = Find(target);
            void Clicked(object sender, RoutedEventArgs e) => clicks++;
            button.Click += Clicked;
            try
            {
                await TaskbarProbe.DragGuestButtonAsync(button, other, bar, () =>
                    bar == _taskbar && bar.Reserved && !_profile.ShowRunningApps && TrialDesktop.Explorer() != 0 &&
                    TaskbarProbe.Find(bar, source) == button && TaskbarProbe.Find(bar, target) == other, retire);
            }
            finally { button.Click -= Clicked; }
        }
        void Click(string name, string label)
        {
            var button = TaskbarProbe.Find(bar, name);
            if (button==null || TaskbarMenus.Prepare(button)?.Items[0] is not MenuItem item || !button.IsVisible ||
                !item.IsEnabled || item.Header as string != label)
                throw new InvalidOperationException("Taskbar pin command unavailable: " + label);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        try
        {
            controller = new TaskbarPinController(folder, Show, _ => { clicks++; return true; },
                row => Task.FromResult<TaskbarPin?>(row.Info.AppKey == pin.Key ? pin : second));
            Show();
            Click("Example · Switch to window", "Pin to taskbar");
            Click(live, "Pin to taskbar");
            apps = [sketch];
            Show();
            CheckOrder(true, pin, second);
            await Drag(closed, live);
            CheckOrder(false, second, pin);
            await Drag(closed, live);
            CheckOrder(true, pin, second);

            // An app closing under the pointer cancels the in-flight move.
            await Drag(live, closed, () => { apps = []; Show(); });
            if (TaskbarProbe.Find(bar, live) != null || clicks != 0 ||
                !new TaskbarPins(folder).Items.SequenceEqual([pin, second]))
                throw new InvalidOperationException("A retired button committed the drag.");
            Click("Sketch · Pinned · Open or switch", "Unpin from taskbar");
            apps = [sketch];
            Show();
            CheckOrder(true, pin);
            await Drag(live, closed);
            CheckOrder(false, pin); // Moving an unpinned app must not pin it.
            apps = [];
            Show();
            Click(closed, "Unpin from taskbar");
            if (new TaskbarPins(folder).Items.Count != 0 || TaskbarProbe.Find(bar, closed) != null)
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
