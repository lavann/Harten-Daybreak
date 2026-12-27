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
        VerifyRunning(pins, file, expect);
        expect(pins.Add(app) && !pins.Add(app with { Name = "Renamed" }) && pins.Add(chrome) &&
            new TaskbarPins(root).Items.SequenceEqual([app, chrome]), "pin order persists without duplicate app keys");
        VerifyOrdering(root, pins, app, chrome, expect);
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

    private static void VerifyRunning(TaskbarPins pins, string file, Action<bool,string> expect)
    {
        SwitchGroup a = new("a","Same label",[],false), b = new("b","Same label",[],true);
        expect(pins.Arrange([a,b]).SequenceEqual(["a","b"]) && pins.Move("a","b",true) &&
            pins.Arrange([a,b]).SequenceEqual(["b","a"]) && pins.Items.Count==0 && !File.Exists(file),
            "moving running apps uses stable keys and creates no pins or files");
        expect(pins.Move("a","a",false) && pins.Move("a","b",true) &&
            pins.Arrange([b,a]).SequenceEqual(["b","a"]) && !pins.Move("missing","a",true) &&
            !pins.Move("b","missing",false) && !pins.Move("missing","missing",true),
            "self and adjacent drops succeed, unknown keys are rejected");
        expect(TaskbarPins.MoveKey(["a","b","a"],"a","b",true)==null &&
            TaskbarPins.MoveKey(["a"," "],"a"," ",false)==null &&
            TaskbarPins.MoveKey(["a","b","c","d"],"a","d",false)!.SequenceEqual(["b","c","a","d"]) &&
            TaskbarPins.MoveKey(["a","b","c","d"],"d","a",true)!.SequenceEqual(["a","d","b","c"]),
            "insertion resolves the target after removal and rejects ambiguous keys");
        pins.Reconcile([]);
        expect(!pins.Move("a","b",false) && !File.Exists(file), "closed unpinned apps cannot be moved");
    }

    private static void VerifyOrdering(string root, TaskbarPins pins, TaskbarPin app, TaskbarPin chrome,
        Action<bool,string> expect)
    {
        string file = Path.Combine(root, TaskbarPins.FileName);
        var a = new SwitchGroup(app.Key,app.Name,[],true);
        var c = new SwitchGroup(chrome.Key,chrome.Name,[],false);
        var d = new SwitchGroup(new string('D',64),"Private display label",[],false);
        var e = new SwitchGroup(new string('E',64),"Private display label",[],false);
        pins.Reconcile([a.Key,d.Key,e.Key,d.Key]);
        using (File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            expect(pins.Move(e.Key,a.Key,false) && pins.Move(d.Key,c.Key,false) &&
                pins.Arrange([a,d,e]).SequenceEqual([e.Key,a.Key,d.Key,c.Key]),
                "running apps can cross pins without writing to the pinned store");
            expect(!pins.Move(c.Key,a.Key,false) && pins.Items.SequenceEqual([app,chrome]) &&
                pins.Arrange([a,d,e]).SequenceEqual([e.Key,a.Key,d.Key,c.Key]),
                "when Windows refuses the pin write neither order changes");
        }
        pins.Reconcile([e.Key,c.Key,d.Key]);
        expect(pins.Arrange([c,d]).SequenceEqual([a.Key,d.Key,c.Key]) &&
            pins.Arrange([e]).SequenceEqual([e.Key,a.Key,c.Key]) &&
            pins.Arrange([d,e,c]).SequenceEqual([e.Key,a.Key,d.Key,c.Key]),
            "monitor projections preserve other monitors' order and closed pins retain their slots");
        expect(pins.Move(c.Key,a.Key,false) && pins.Arrange([e,c,d]).SequenceEqual([e.Key,c.Key,a.Key,d.Key]) &&
            new TaskbarPins(root).Items.SequenceEqual([chrome,app]),
            "only the relative order of pins survives restart");
        string data = File.ReadAllText(file);
        expect(!data.Contains(d.Key) && !data.Contains(e.Key) && !data.Contains(d.Name),
            "moving pins never serializes temporary groups or display labels");
        var extra = app with { Key=e.Key,Name="Studio" };
        expect(pins.Add(extra) && new TaskbarPins(root).Items.SequenceEqual([extra,chrome,app]) &&
            pins.Remove(extra) && pins.Arrange([d,e]).SequenceEqual([e.Key,c.Key,a.Key,d.Key]),
            "pin and unpin a running group without moving it");
        pins.Reconcile([c.Key,d.Key]);
        expect(!pins.Move(e.Key,c.Key,false) && pins.Arrange([d,e]).SequenceEqual([c.Key,a.Key,d.Key,e.Key]),
            "after the final window closes its unpinned group reopens at the end");
        expect(pins.Move(a.Key,c.Key,false) && pins.Items.SequenceEqual([app,chrome]),
            "restore the original pin order");
        pins.Reconcile([]);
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
            expect(first.Pins.Move(app.Key,chrome.Key,true) &&
                WorkspaceLibraries.Open(root,id).Pins.Items.SequenceEqual([chrome,app]) &&
                new TaskbarPins(root).Items.SequenceEqual([app,chrome]),
                "workspace pin order survives reopening independently of the default store");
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
