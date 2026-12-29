using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class InstalledShellChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        var maps = new InstalledApp("system:charmap", "Character Map", "Windows", "");
        var editor = new InstalledApp("app:sample", "Sample Editor", "Start", "");
        var link = new InstalledApp("lnk:sample", "Sample Editor Plus", "My shortcuts", "");
        InstalledApp[] apps = [editor, maps, link];
        expect(AppCatalog.IconFor(maps.Id) is { } known &&
            AppCatalog.IconSource(known) == (null, InstalledShell.UtilityPath("charmap")),
            "the independent app list can display a built-in utility before the catalogue loads");
        expect(AppCatalog.IconFor(@"C:\Example\Editor.exe") == null &&
            AppCatalog.IconFor("system:../unknown") == null && AppCatalog.IconFor("agent:example") == null &&
            AppCatalog.IconSource(new("lnk:unknown", -1)) == default,
            "unrecognised app identities and search paths cannot supply icon sources");
        HashSet<string> pins = [link.Id];
        expect(InstalledShell.Search(apps, "  CHARMAP ", pins).First() == maps &&
            InstalledShell.Search(apps, "Sample Editor", pins).First() == editor,
            "an exact application or utility name outranks partial pinned matches");
        expect(InstalledShell.Search(apps, "", pins).SequenceEqual([link, maps, editor]) &&
            InstalledShell.Search(apps, "Sampel", pins).Contains(editor),
            "session pins lead the app list and fuzzy name matching still works");
        expect(InstalledShell.UtilityPath("charmap") == Path.Combine(Environment.SystemDirectory, "charmap.exe") &&
            InstalledShell.UtilityPath("msinfo32") == Path.Combine(Environment.SystemDirectory, "msinfo32.exe"),
            "native Windows utilities use the Windows system directory");
        foreach (string name in new[] { "", "..\\charmap", "charmap.exe", "charmap /x", "explorer", @"C:\Test\Other.exe" })
            expect(InstalledShell.UtilityPath(name) == null, "user text cannot become a native command");
        expect(!InstalledShell.AllowedApp(editor with { Id = "builtin:explorer" }) &&
            !InstalledShell.AllowedIdentity("MICROSOFT.Windows.Explorer") &&
            !InstalledShell.AllowedIdentity("Microsoft.Windows.Explorer_abc!App") &&
            !InstalledShell.AllowedIdentity("File Explorer") && InstalledShell.AllowedApp(link),
            "Explorer identities are excluded without hiding ordinary applications");
        expect(InstalledShell.LocalProgram(@"C:\Example\Editor.exe") &&
            !InstalledShell.LocalProgram(@"\\host\share\Editor.exe") && !InstalledShell.LocalProgram("//host/share/Editor.exe") &&
            !InstalledShell.LocalProgram("Editor.exe") && !InstalledShell.LocalProgram(@"C:\File:Editor.exe") &&
            !InstalledShell.LocalProgram(@"C:\Test\Folder") && !InstalledShell.LocalProgram(@"C:\Test\file.lnk") &&
            !InstalledShell.LocalProgram(@"C:\Windows\Explorer.exe") && !InstalledShell.LocalProgram(@"D:\Fake\Harten.Daybreak.exe"),
            "replacement shortcut targets must be local programs and cannot restart the Windows or Daybreak shell");
        expect(!AppCatalog.AvailableInShell(link) && AppCatalog.WindowKey(link) == null &&
            !AppCatalog.Launch(link, independent: true),
            "an unregistered launcher item is rejected before a launch can be attempted");

        var bounds = new WorkspaceBounds(0, 0, 640, 480);
        var info = new WorkspaceWindow("app", "Sample", "session", "", "screen", bounds, bounds, "Normal");
        uint pid = Environment.ProcessId == 76 ? 77u : 76u;
        var first = new LiveWindow(40, pid, "Same title", info) { ProcessStarted = 1000 };
        var second = first with { Handle = 41, Info = info with { SessionKey = "second" } };
        LiveWindow[] windows = [first, second];
        string key = InstalledShell.Key(first);
        expect(key == "window:session" && key != InstalledShell.Key(second) &&
            InstalledShell.Resolve(windows, key, 40, pid) == first,
            "windows with identical titles get separate shell identities");
        expect(InstalledShell.Resolve(windows, key, 41, pid) == null &&
            InstalledShell.Resolve(windows, key, 40, pid + 1) == null &&
            InstalledShell.Resolve([first with { Info = info with { SessionKey = "recycled" } }], key, 40, pid) == null &&
            InstalledShell.Resolve([first with { ProcessStarted = null }], key, 40, pid) == null &&
            InstalledShell.Resolve([], key, 40, pid) == null,
            "stale, mismatched, recycled and unverified Windows targets fail closed");
    }
}
