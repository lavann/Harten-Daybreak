using System;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class DesktopPreferencesChecks
{
    internal static void Run(string folder, Action<bool,string> expect)
    {
        var path = Path.Combine(folder, "looks");
        var original = DesktopPreferences.Load(path);
        expect(original.DirectTaskbar,"default Win32 taskbar renderer");
        expect(original.Valid && !original.Enabled && !original.BarTop && original.BarSize == "Standard" &&
            !original.BarAutoHide && original.Shortcuts.Count == 0, "upgrades leave desktop opt-in and preserve fixed taskbar");
        string workspace = Guid.NewGuid().ToString("D");
        var look = original.WithPicture("main", "", "Ocean").WithPicture("main", workspace, "Dusk")
            .WithPicture("external", "", @"C:\Samples\Sunrise.PNG") with
            { Enabled = true, Hidden = ["Heading"], BarTop = true, BarSize = "Compact", BarAutoHide = true, DirectTaskbar=false,
              Shortcuts = new() { ["gallery"] = "G", ["daybreak-files"] = "E" } };
        expect(look.Valid && look.Picture("main", workspace) == "Dusk" && look.Picture("main", null) == "Ocean" &&
            look.Picture("external",workspace) == @"C:\Samples\Sunrise.PNG" && look.Picture("other",workspace) == "Sunrise",
            "pictures fall back per display and workspace");
        expect(look.WithPicture("main", workspace, null).Picture("main",workspace) == "Ocean" &&
            look.Picture("main",workspace) == "Dusk", "clearing an override leaves other scopes intact");
        foreach (var bad in new[]{ @"\\server\share\a.jpg","https://example.org/pic.png",@"C:\Samples\a.jpg:x.png",
            @"C:\Images\..\a.png","../sunrise.jpg","C:Test.png",@"C:\Images\link.lnk" })
            expect(!look.WithPicture("main","",bad).Valid,"reject ambiguous and remote picture paths");
        foreach (var bad in new[]{"P","D","T","W","F11","", "Win+E","a"})
            expect(!(look with { Shortcuts = new(){ ["gallery"]=bad } }).Valid,"leave recovery and reserved keys alone");
        expect(!(look with { Shortcuts = new(){ ["gallery"]="E",["note"]="E" } }).Valid &&
            !(look with { Shortcuts = new(){ ["unknown"]="G" } }).Valid,"unique allowlisted shortcut targets only");
        expect(!(look with { BarSize="Huge" }).Valid && !(look with { Hidden=["AgentTile"] }).Valid &&
            !(look with { Pictures=[..look.Pictures,look.Pictures[0]] }).Valid,"validate taskbar, widgets and unique scopes");
        look.Save(path);
        var saved = DesktopPreferences.Load(path);
        expect(!saved.DirectTaskbar,"taskbar compatibility mode survives reload");
        expect(saved.Enabled && saved.BarTop && saved.BarAutoHide && saved.BarSize == "Compact" &&
            saved.Shortcuts["gallery"] == "G" && saved.Hidden.SequenceEqual(["Heading"]) &&
            saved.Picture("main",workspace) == "Dusk", "desktop preferences survive a restart");
        expect(DesktopPreferences.Current == original || !DesktopPreferences.Current.Enabled, "loading a session does not enable it");
        var file = Path.Combine(path,DesktopPreferences.FileName);
        const string corrupt = """{"Shortcuts":null}""";
        File.WriteAllText(file,corrupt);
        bool refused = false;
        try { DesktopPreferences.Load(path); } catch (InvalidDataException) { refused = true; }
        expect(refused && File.ReadAllText(file)==corrupt, "keep invalid settings for repair");
        File.Delete(file);
        Directory.Delete(path);
    }
}
