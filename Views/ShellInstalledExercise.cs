using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Daybreak;

internal sealed partial class ShellHome
{
    // In the hosted replacement check only, retain the process handle for the
    // whole round trip and never act on a pre-existing copy of Character Map.
    internal async Task ExerciseInstalledAsync()
    {
        if (!ShellTrial.Hosted || !InstalledReady || _installedClock == null)
            throw new InvalidOperationException("A hosted replacement desktop is required.");
        OpenInstalled("charmap");
        if (Tool("apps") is not ShellInstalledView { IsVisible: true, Selection.Id: "system:charmap" } picker)
            throw new InvalidOperationException("Installed apps search did not select Character Map.");
        picker.PinApp.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!_installedPins.Contains("system:charmap") || !_windowPins.TryGetValue("system:charmap", out var pin) ||
            pin.Launcher.Parent == null || (string)pin.Launcher.Tag != "pin:system:charmap")
            throw new InvalidOperationException("The selected application was not pinned to the taskbar.");
        for (int retry = 0; retry < 60 && pin.Launcher.Content is StartIcon { Source: null }; retry++)
            await Task.Delay(50);
        if (pin.Launcher.Content is not StartIcon { IconKey.Id: "system:charmap", Source.IsFrozen: true,
            Fallback.Visibility: Visibility.Collapsed })
            throw new InvalidOperationException("The pinned Windows utility did not display its icon.");
        picker.PinApp.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (_installedPins.Contains("system:charmap") || _windowPins.ContainsKey("system:charmap") ||
            pin.Launcher.Parent != null)
            throw new InvalidOperationException("The application pin remained on the taskbar.");
        picker.Close();

        using var process = StartInstalledUtility("charmap") ??
            throw new InvalidOperationException("Character Map failed to launch.");
        uint pid = (uint)process.Id;
        long started = process.StartTime.ToFileTimeUtc();
        LiveWindow? Fixture() => InstalledWindows.FirstOrDefault(row => row.ProcessId == pid &&
            row.ProcessStarted == started && string.Equals(Path.GetFileName(row.ImagePath),
                "charmap.exe", StringComparison.OrdinalIgnoreCase));

        async Task WaitFor(Func<bool> ready, string message)
        {
            for (int n = 0; n < 80 && InstalledReady; n++)
            {
                if (ready()) return;
                if (n % 3 == 0) RefreshInstalledApps();
                await Task.Delay(100);
            }
            throw new InvalidOperationException(message);
        }

        bool requested = false;
        try
        {
            await WaitFor(() => Fixture() is { } live && IsInstalledTarget(live),
                "The new Character Map window was not discovered.");
            var row = Fixture()!;
            var target = InstalledTargets().Single(t => t.Key == InstalledKey(row));
            await ExerciseReplacementSwitchAsync(row);
            if (!MinimiseInstalled(target)) throw new InvalidOperationException("Minimise request failed.");
            await WaitFor(() => Fixture()?.Info.State == "Minimized", "Character Map did not minimise.");
            if (!await ActivateInstalled(target))
                throw new InvalidOperationException("Character Map did not restore to the foreground.");
            await WaitFor(() => Fixture()?.Info.State == "Normal", "Restored window state was not observed.");
            requested = CloseInstalled(target);
            if (!requested) throw new InvalidOperationException("Character Map close request failed.");
            await WaitFor(() => process.HasExited && Fixture() == null && !IsInstalledTarget(target),
                "The closed process remained in the switcher.");
        }
        finally
        {
            if (!requested && !process.HasExited && InstalledReady && Fixture() is { } row &&
                InstalledTargets().FirstOrDefault(t => t.Key == InstalledKey(row)) is { } target)
                CloseInstalled(target);
        }
    }
}
