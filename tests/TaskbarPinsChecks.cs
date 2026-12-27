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
        VerifyWorkspacePins(root,pins,app,chrome,expect);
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

    private static void VerifyWorkspacePins(string root, TaskbarPins defaults, TaskbarPin app, TaskbarPin chrome,
        Action<bool,string> expect)
    {
        var id = Guid.NewGuid();
        string gallery = Path.Combine(root, WidgetCatalogue.FileName);
        var firstFolder = Path.Combine(root, $"workspace-{id:N}");
        var secondId = Guid.NewGuid();
        var secondFolder = Path.Combine(root, $"workspace-{secondId:N}");
        bool Refused(Guid value)
        {
            try { WorkspaceLibraries.Open(root,value); }
            catch (InvalidDataException) { return true; }
            return false;
        }
        try
        {
            expect(Refused(Guid.Empty) && !Directory.Exists(Path.Combine(root,$"workspace-{Guid.Empty:N}")),
                "empty workspace ID never creates a local settings folder");
            var global = new WidgetCatalogue(root);
            global.SetVisible("clock",true);
            global.Move("clock",.1,.4);
            var first = WorkspaceLibraries.Open(root,id);
            expect(first.Id==id && first.Pins.Items.SequenceEqual(defaults.Items) &&
                first.Gallery.Slots.SequenceEqual(global.Slots), "seed only validated global pins and gallery");
            expect(first.Pins.Remove(app) && defaults.Items.SequenceEqual([app,chrome]),
                "workspace unpin leaves standard taskbar untouched");
            first.Gallery.Move("clock",.6,.7);
            first.Gallery.SetVisible("clock",false);
            var second = WorkspaceLibraries.Open(root,secondId);
            expect(second.Pins.Items.SequenceEqual([app,chrome]) && second.Gallery.Slots.SequenceEqual(global.Slots),
                "new workspace starts from the standard stores");
            global.SetVisible("week",true);
            var restored = WorkspaceLibraries.Open(root,id);
            expect(restored.Pins.Items.SequenceEqual([chrome]) &&
                restored.Gallery.Slots.Single(s=>s.Key=="clock") is { Visible:false,X:.6,Y:.7 } &&
                !restored.Gallery.Slots.Single(s=>s.Key=="week").Visible,
                "returning to the workspace preserves its independent pin, visibility and position changes");
            string damaged = Path.Combine(firstFolder,TaskbarPins.FileName);
            File.WriteAllText(damaged,"{");
            expect(Refused(id) && File.ReadAllText(damaged)=="{" &&
                new TaskbarPins(root).Items.SequenceEqual(defaults.Items), "never replace malformed workspace pins");
        }
        finally
        {
            File.Delete(gallery);
            foreach (var path in new[] { firstFolder,secondFolder })
            {
                if (!Directory.Exists(path)) continue;
                File.Delete(Path.Combine(path,TaskbarPins.FileName));
                File.Delete(Path.Combine(path,WidgetCatalogue.FileName));
                Directory.Delete(path);
            }
        }
    }
}
