using System;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal static class ShellSessionChecks
{
    internal static void Run(Action<bool,string> expect)
    {
        var area = new WorkspaceBounds(-1600, 64, 1600, 900);
        var left = SnapLayout.Target(area, SnapZone.Left);
        var tool = new ShellSessionWindow("note", "Desk", area, left, "Normal");
        var app = tool with { Key = "notepad", Bounds = SnapLayout.Target(area, SnapZone.Right) };
        var look = new ShellLook(new DesktopPreferences { Enabled = true, Icons = false, BarTop = true,
            Hidden = ["Clock"], BarSize = "Compact" }.WithPicture("main", "", "Ocean"), "");
        var saved = new ShellSession([tool, app], null) { Look = look };
        var onLeft = saved with { Look = look with { Sidebar = true, SidebarLeft = true } };
        expect(JsonSerializer.Deserialize<ShellSession>(JsonSerializer.Serialize(onLeft))?.Look is
            { Sidebar: true, SidebarLeft: true }, "shell appearance restores the selected sidebar edge");
        var oldLook = JsonSerializer.Serialize(look with { Sidebar = true });
        expect(!oldLook.Contains("SidebarLeft") && JsonSerializer.Deserialize<ShellLook>(oldLook)?.SidebarLeft == false,
            "existing shell sessions keep the right sidebar");
        expect((look with { Pins=["sessions","keyboard","calc"], Sidebar=true }).Valid &&
            !(look with { Pins=["sessions","sessions"] }).Valid && !(look with { Pins=["external.exe"] }).Valid,
            "shell pins are distinct approved keys only");
        expect(saved.Valid && saved.Count == 2 && tool.Name == "Scratchpad" && !tool.External && app.External,
            "identify shell slots by built-in keys");
        expect(tool.Allowed(false, false) && !app.Allowed(false,true) && !app.Allowed(true,false) &&
            app.Allowed(true,true), "VM slots need a live trial and current catalogue approval");
        foreach (string key in new[] { "calc", "controls", "tasks", "activity", "monitor", "files", "note", "notepad", "charmap", "winver" })
            expect((tool with { Key = key }).Valid, "known shell session slot");
        foreach (string bad in new[] { "sessions", "", "cmd", "calc.exe", "https://example.invalid", @"C:\Demo.exe", "calc /x", "NOTE" })
            expect(!(tool with { Key = bad }).Allowed(true,true), "unapproved shell session target");
        expect(!(saved with { Windows = [tool, tool] }).Valid &&
            !(saved with { Windows = [null!] }).Valid && !(saved with { Windows = null! }).Valid,
            "reject repeated or missing slots before restore");
        expect(!(tool with { Area = default }).Valid && !(tool with { Bounds = default }).Valid &&
            !(tool with { Device = "\n" }).Valid && !(tool with { State = "Hidden" }).Valid &&
            !(tool with { RestoreMaximized = true }).Valid, "validate window geometry and state");
        expect((tool with { State = "Minimized", RestoreMaximized = true }).Valid,
            "hidden tool can recover its original maximised state");
        expect(new ShellSession([],null) { Look = look }.Valid && !new ShellSession([],null).Valid &&
            !(saved with { Look = look with { Workspace = "arbitrary" } }).Valid &&
            !(saved with { Look = look with { Preferences = look.Preferences with { BarSize = "wrong" } } }).Valid,
            "a separate optional style is validated before applying");
        var files = new FilesSession([new FilesTab(new FilesPane(@"C:\Studio"))]);
        var browser = tool with { Key = "files" };
        expect(new ShellSession([browser],files).Valid && !new ShellSession([tool],files).Valid &&
            !new ShellSession([browser],null).Valid && !new ShellSession([browser],new FilesSession([])).Valid,
            "only a Files slot can restore a validated folder list");

        var main = new WorkspaceScreen("Primary",new(0,81,1171,775),true);
        var other = new WorkspaceScreen("Desk",new(-1201,26,1201,820),false);
        var restored = tool.Target([main,other],true,true,left);
        expect(restored.Bounds == SnapLayout.Target(other.Area,SnapZone.Left) && restored.State == "Normal",
            "match the original display despite a new resolution");
        var changed = tool.Target([main],true,true,left);
        var adjacent = app.Target([main],true,true,left);
        expect(changed.Bounds.Left == main.Area.Left && changed.Bounds.Right == adjacent.Bounds.Left &&
            adjacent.Bounds.Right == main.Area.Right && changed.Bounds.Top == main.Area.Top &&
            changed.Bounds.Bottom == main.Area.Bottom, "retain shared edges after display removal");
        var maximized = tool with { State = "Maximized" };
        expect(maximized.Target([main],true,true,left) == (main.Area,"Normal") &&
            maximized.Target([main],false,true,left) == (changed.Bounds,"Maximized"),
            "reserve taskbar and return strip on the independent desktop");
        var fixedBox = (tool with { Key = "winver" }).Target([main],true,false,new(0,0,410,252)).Bounds;
        expect(fixedBox.Width == 410 && fixedBox.Height == 252 && fixedBox.Top >= main.Area.Top,
            "retain the native size of a fixed dialog");

        string json = JsonSerializer.Serialize(saved);
        var restoredSession = JsonSerializer.Deserialize<ShellSession>(json);
        expect(restoredSession is { Valid:true, Look.Preferences.BarTop:true } &&
            restoredSession.Windows.SequenceEqual(saved.Windows) &&
            !json.Contains("Scratchpad") && !json.Contains("External") && !json.Contains("Count") && !json.Contains("Title"),
            "shell storage contains only launch keys, geometry and the selected look");
    }
}
