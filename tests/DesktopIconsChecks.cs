using System;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class DesktopIconsChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        const string known = @"C:\Public\Desktop";
        var ignore = FileInventory.ListingIgnore(known.ToUpperInvariant(), known);
        expect(ignore == FileAttributes.Hidden &&
            FileInventory.ListingIgnore(known + @"\Private", known) == 0 &&
            FileInventory.ListingIgnore(@"C:\Other\Desktop", known) == 0 &&
            FileInventory.ExcludedAttributes((FileAttributes.Hidden | FileAttributes.ReparsePoint) & ~ignore),
            "only the exact Public Desktop has a hidden-folder exception, never links or its children");
        var home = Directory.CreateDirectory(Path.Join(folder, "desktop-fixture")).FullName;
        var settings = Path.Join(folder, "icon-settings");
        string project = FileOperations.CreateFolder(home, "Project");
        string report = Path.Join(home, "Review.txt"), link = Path.Join(home, "Sample.LNK");
        File.WriteAllText(report, "Sample");
        File.WriteAllText(link, "Fictional shortcut metadata");
        try
        {
            var rows = DesktopItems.Read(home, default).Items;
            expect(rows.Length == 3 && rows[0].Path == project && rows[1].Path == report && rows[2].Path == link,
                "desktop uses the local Files listing with folders first");
            var shared = Directory.CreateDirectory(Path.Join(folder, "public-desktop-fixture")).FullName;
            string commonLink = Path.Join(shared, "Public.lnk");
            string duplicate = Path.Join(shared, "REVIEW.txt");
            try
            {
                File.WriteAllText(commonLink, "Mock link");
                File.WriteAllText(duplicate, "A duplicate name");
                var both = DesktopItems.Read(home, default, shared);
                expect(both.Items.Length == 4 && both.Personal == home && both.Common == shared &&
                    both.Items.Contains(rows[1]) && !both.Items.Any(i => i.Path == duplicate),
                    "merge personal and public desktops with personal names taking precedence");
                var publicItem = both.Items.Single(i => i.Path == commonLink);
                expect(FileBrowser.IsCurrent(publicItem) && DesktopItems.ActionFor(publicItem, true) == DesktopAction.Select &&
                    DesktopItems.ActionFor(publicItem, false) == DesktopAction.ConfirmShortcut,
                    "public shortcuts retain their original identity, path and shell restrictions");
                expect(DesktopItems.Read(home, default, Path.Join(shared, "Missing")).Items.SequenceEqual(rows),
                    "a missing public desktop leaves the personal items available");
                expect(DesktopItems.Read(Path.Join(home, "Missing"), default, shared) is { Personal: null, Items.Length: 2 } &&
                    DesktopItems.Read(shared, default, shared).Personal == null,
                    "a public-only listing never supplies a destination for New folder");
            }
            finally
            {
                File.Delete(commonLink);
                File.Delete(duplicate);
                Directory.Delete(shared);
            }
            expect(DesktopItems.ActionFor(rows[0], true) == DesktopAction.Folder &&
                rows.Skip(1).All(row => DesktopItems.ActionFor(row, true) == DesktopAction.Select),
                "the shell only navigates to or selects desktop items in Files");
            expect(DesktopItems.ActionFor(rows[1], false) == DesktopAction.Document &&
                DesktopItems.ActionFor(rows[2], false) == DesktopAction.ConfirmShortcut &&
                DesktopItems.ActionFor(rows[2] with { Name = "Sample\u202e.lnk" }, false) == DesktopAction.Select &&
                DesktopItems.ActionFor(rows[2] with { Name = "Sample.exe", Path="Sample.exe" }, false) == DesktopAction.Document,
                "desktop shortcuts require confirmation and explicit associations reject disguised names");
            expect(FileBrowser.IsCurrent(rows[1]), "desktop revalidates against the original file");
            File.AppendAllText(report, " changed");
            expect(!FileBrowser.IsCurrent(rows[1]), "desktop rejects changed files");
            string? checkedPath = null;
            FileOperations.WithDesktopShortcut(rows[2], path => checkedPath = path);
            expect(checkedPath == link, "shortcut verification hands off only the selected path");
            checkedPath = null;
            File.AppendAllText(link, " changed");
            try { FileOperations.WithDesktopShortcut(rows[2], path => checkedPath = path); }
            catch (InvalidOperationException) { }
            expect(checkedPath == null, "reject a changed shortcut before handing off to Windows");

            string[] names = rows.Select(row => row.Name).ToArray();
            IconCell[] cells = [new(0, 0), new(0, 1), new(1, 0), new(1, 1)];
            var layout = new DesktopIconsLayout(settings, "one", home);
            var original = layout.Arrange(names, cells);
            expect(!layout.Custom && original[names[0]] == cells[0] && !Directory.Exists(settings),
                "displaying icons does not write a layout");
            expect(layout.Move(original, names[0], cells[1]), "desktop drop saves the swap");
            var loaded = new DesktopIconsLayout(settings, "one", home);
            var swapped = loaded.Arrange(names, cells);
            expect(swapped[names[0]] == cells[1] && swapped[names[1]] == cells[0] &&
                swapped[names[2]] == cells[2], "desktop positions survive recreation");
            expect(loaded.Move(swapped, names[2], cells[3]) &&
                loaded.Arrange(["Another", .. names], cells)["Another"] == cells[2],
                "an added file occupies the free cell");
            var smaller = loaded.Arrange(names, cells[..2]);
            expect(smaller.Count == 2 && smaller.Values.Distinct().Count() == 2 &&
                loaded.Arrange(names, cells)[names[2]] == cells[3],
                "reflow omits overflow without erasing a preferred position");
            expect(!new DesktopIconsLayout(settings, "two", home).Custom &&
                !new DesktopIconsLayout(settings, "one", project).Custom, "layouts are scoped to a folder and display");
            var trial = new DesktopIconsLayout(null, "one", home);
            expect(!trial.Custom && trial.Move(swapped, names[2], cells[3]) &&
                !new DesktopIconsLayout(null, "one", home).Custom, "shell positions stay in memory");
            string file = Directory.GetFiles(settings).Single();
            expect(!File.ReadAllText(file).Contains(names[1], StringComparison.Ordinal), "icon layout omits filenames");
            expect(loaded.Reset() && !new DesktopIconsLayout(settings, "one", home).Custom, "reset restores automatic layout");
            File.WriteAllText(file, "{");
            var damaged = new DesktopIconsLayout(settings, "one", home);
            expect(!damaged.Custom && !damaged.Move(original, names[0], cells[2]) &&
                File.ReadAllText(file) == "{", "invalid layouts remain intact while the session can rearrange icons");
        }
        finally
        {
            File.Delete(report);
            File.Delete(link);
            Directory.Delete(project);
            Directory.Delete(home);
            if (Directory.Exists(settings))
            {
                foreach (var file in Directory.GetFiles(settings, "desktop-icons-*.json")) File.Delete(file);
                Directory.Delete(settings);
            }
        }
    }
}
