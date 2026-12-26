using System;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class TaskbarPinsChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        string root = Directory.CreateDirectory(Path.Combine(folder, "pins-" + Guid.NewGuid().ToString("N"))).FullName;
        try { Verify(root, expect); }
        finally
        {
            File.Delete(Path.Combine(root, TaskbarPins.FileName));
            File.Delete(Path.Combine(root, "Example.exe"));
            Directory.Delete(root);
        }
    }

    private static void Verify(string root, Action<bool, string> expect)
    {
        string file = Path.Combine(root, TaskbarPins.FileName);
        var app = new TaskbarPin(new string('A', 64), "Sample", "app:" + new string('B', 64));
        var chrome = new TaskbarPin(new string('C', 64), "Browser 2", ChromeProfile: true);
        var pins = new TaskbarPins(root);
        expect(!File.Exists(file) && pins.Items.Count == 0, "taskbar pins require explicit opt-in");
        expect(pins.Add(app) && !pins.Add(app with { Name = "Renamed" }) && pins.Add(chrome) &&
            new TaskbarPins(root).Items.SequenceEqual([app, chrome]), "pin order persists without duplicate app keys");
        var open = new SwitchGroup[] { new("Other", "Other", [], false), new(app.Key, "Sample", [], true) };
        expect(TaskbarPins.Order(pins.Items, open).SequenceEqual([app.Key, chrome.Key, "Other"]) &&
            TaskbarPins.Order(pins.Items, []).SequenceEqual([app.Key, chrome.Key]),
            "closed pins keep their positions and running apps take the pin slot");
        expect(!pins.Remove(app with { Name = "Stale" }) && pins.Remove(app) && !pins.Remove(app) &&
            new TaskbarPins(root).Items.Single() == chrome, "unpin only the exact current target");
        expect(!pins.Add(app with { CatalogId = "cmd.exe" }) && !pins.Add(app with { Name = "path\\file" }) &&
            !pins.Add(app with { ChromeProfile = true }) && !pins.Add(app with { Key = "unverified" }),
            "reject paths or commands masquerading as registered apps");
        string image = Path.Combine(root, "Example.exe");
        File.WriteAllText(image, "Synthetic fixture only");
        string hash;
        using (var stream = TaskbarPin.OpenImage(image)!) hash = TaskbarPin.Hash(stream);
        var local = app with { Executable = image, CatalogId = null, Fingerprint = hash };
        expect(pins.Add(local) && new TaskbarPins(root).Find(local.Key) == local,
            "record a local file identity without a command or window title");
        File.WriteAllText(image, "Replaced");
        using (var changed = TaskbarPin.OpenImage(image)!)
            expect(TaskbarPin.Hash(changed) != local.Fingerprint, "replacement executable invalidates pin fingerprint");
        expect(!(local with { Executable = @"\\host\app.exe" }).Valid &&
            !(local with { Executable = @"C:\foo\..\app.exe" }).Valid && !(local with { Executable = "app.exe" }).Valid &&
            !(local with { Executable = @"C:\file.exe --run" }).Valid && !(local with { Executable = @"C:\file.exe:stream.exe" }).Valid &&
            !(local with { Fingerprint = null }).Valid, "reject network, relative, argument, stream and incomplete executable targets");
        File.WriteAllText(file, "{");
        var damaged = new TaskbarPins(root);
        expect(!damaged.Add(app) && File.ReadAllText(file) == "{", "never overwrite a damaged taskbar pin store");
    }
}
