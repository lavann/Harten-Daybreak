using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Daybreak;

internal static class FileBrowserChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        CheckDirectoryFormats(expect);
        expect(FileInventory.VisibleInFiles(FileAttributes.ReparsePoint | FileAttributes.Directory, 0x9000701A, false)
            && FileInventory.VisibleInFiles(FileAttributes.Offline, 0, false) &&
            !FileInventory.VisibleInFiles(FileAttributes.ReparsePoint, 0xA000000C, true) &&
            !FileInventory.VisibleInFiles(FileAttributes.ReparsePoint, 0xA0000003, true) &&
            !FileInventory.VisibleInFiles(FileAttributes.ReparsePoint, 0, true),
            "recognise OneDrive placeholders while excluding symlinks, junctions and unknown reparse points");
        expect(FileBrowser.Normalize("c:/Project files/") == @"C:\Project files" &&
            FileBrowser.Normalize(@"C:\") == @"C:\" && FileBrowser.Parent(@"C:\") == null &&
            FileBrowser.Parent(@"C:\Projects") == @"C:\", "normalise local paths and stop at the drive root");
        foreach (string bad in new[] { "", @"..", @"C:relative", @"\absolute", @"\\server\share", "//server/share",
            @"\\?\C:\Files", @"\\.\PhysicalDrive0", @"C:\Projects\..\Other", @"C:\Temp\AUX", @"C:\NUL.txt",
            @"C:\COM1.txt", @"C:\name:stream", @"C:\name.", @"C:\name ", @"C:\*.txt" })
            expect(Throws<ArgumentException>(() => FileBrowser.Normalize(bad)), "reject ambiguous and non-local paths");
        expect(FileBrowser.Local(DriveType.Fixed) && FileBrowser.Local(DriveType.Removable) &&
            !FileBrowser.Local(DriveType.Network) && !FileBrowser.Local(DriveType.NoRootDirectory) &&
            !FileBrowser.Local(DriveType.Unknown), "reject network and unavailable drives before listing");

        var history = new FolderHistory();
        history.Previous();
        history.Next();
        expect(history.Current == null && history.Back == null && history.Forward == null, "empty history is inert");
        history.Visit(@"C:\First");
        history.Visit(@"C:\Second");
        history.Previous();
        history.Visit("c:/FIRST/");
        expect(history.Back == null && history.Current == @"C:\First" && history.Forward == @"C:\Second",
            "refreshing an existing path keeps forward history");
        history.Next();
        expect(history.Current == @"C:\Second" && history.Back == @"C:\First", "navigate forward");
        history.Previous();
        history.Visit(@"D:\Third");
        expect(history.Forward == null && history.Current == @"D:\Third" && history.Back == @"C:\First",
            "opening another location replaces forward history");
        expect(Throws<ArgumentException>(() => history.Visit("bad")) && history.Current == @"D:\Third",
            "invalid history entries cannot displace the last folder");

        string home = Directory.CreateDirectory(Path.Combine(folder, "browser-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string sub = Directory.CreateDirectory(Path.Combine(home, "bin")).FullName;
            string empty = Directory.CreateDirectory(Path.Combine(home, "Empty")).FullName;
            File.WriteAllText(Path.Combine(sub, "nested.txt"), "fixture");
            string hidden = Directory.CreateDirectory(Path.Combine(home, "Hidden")).FullName;
            File.SetAttributes(hidden, FileAttributes.Hidden);
            string ignored = Path.Combine(home, "system.txt");
            File.WriteAllText(ignored, "fixture");
            File.SetAttributes(ignored, FileAttributes.System);
            string path = Path.Combine(home, "Quarterly report.txt");
            File.WriteAllText(path, "123");
            var stamp = DateTime.UnixEpoch.AddYears(50);
            File.SetLastWriteTimeUtc(path, stamp);
            FolderListing listing;
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                listing = FileBrowser.Read(home + "\\", default);
            expect(listing.Path == home && listing.Items.Length == 3 && !listing.Truncated && listing.Skipped == 2 &&
                listing.Items.Count(i => i.IsFolder) == 2 && listing.Items.Any(i => i.Path == sub && i.SizeLabel == ""),
                "list one directory and omit hidden and system entries without reading file contents");
            var revealed = FileBrowser.Browse(home, default, true);
            expect(revealed.Items.Length == 5 && revealed.Items.Count(i => i.Hidden && i.ViewOnly) == 2 &&
                FileBrowser.Browse(home, default, false).Items.Length == 3 &&
                FileBrowser.Browse(hidden, default, true).Items.Length == 0 &&
                FileBrowser.Read(home, default).Skipped == 2, "visibility is limited to interactive navigation");
            var system = revealed.Items.Single(i => i.Path == ignored);
            expect(FileInventory.CheckVisibleFile(system, default, default) &&
                !FileInventory.CheckVisibleFile(system with { Size = 2000 }, default, default) &&
                !FileInventory.CheckVisibleFile(system with { OnlineOnly = true }, new byte[7], default) &&
                !FileBrowser.IsCurrent(system), "explicit protected view rechecks identity and never hydrates an online-only file");
            var file = listing.Items.Single(i => !i.IsFolder);
            expect(file.Path == path && file.Size == 3 && file.Type == "TXT file" && file.ModifiedUtc == stamp &&
                file.SizeLabel == "3 B" && file.ModifiedLabel.Length > 0 && file.FileId != Guid.Empty &&
                listing.Items.All(i => i.Volume == file.Volume && i.FileId != Guid.Empty),
                "file and folder metadata include native identity, size and modification time");
            expect(FileBrowser.Read(empty, default) is { Items.Length: 0, Truncated: false, Skipped: 0 } &&
                FileBrowser.Read(sub, default).Items is [{ Name: "nested.txt" }], "browse a child explicitly");
            expect(Throws<IOException>(() => FileBrowser.Read(hidden, default)) &&
                Throws<IOException>(() => FileBrowser.Read(path, default)) &&
                Throws<IOException>(() => FileBrowser.Read(Path.Combine(home, "absent"), default)),
                "inaccessible, missing and non-directory paths do not look like empty folders");
            expect(FileBrowser.ReadBounded(home, default, 2) is { Items.Length: 2, Truncated: true } &&
                !FileBrowser.ReadBounded(home, default, 3).Truncated, "only flag truncation if another result exists");

            FileItem[] Filter(string query) => FileBrowser.Filter(listing.Items, query, "Name", false, default);
            expect(Filter("report").Single() == file && Filter("repotr").Single() == file &&
                Filter("qrt").Single() == file && Filter("  BIN ").Single().IsFolder,
                "filter by name, spelling, initials and folder name");
            expect(Filter("browser-").Length == 0 && Filter("123").Length == 0 && Filter("nested.txt").Length == 0,
                "filter never searches parent names, contents or descendants");
            var cancelled = new CancellationToken(true);
            expect(Throws<OperationCanceledException>(() => FileBrowser.Read(home, cancelled)) &&
                Throws<OperationCanceledException>(() => FileBrowser.Filter([], "", "Name", false, cancelled)),
                "cancelled navigation and filtering return no partial listing");
            CheckPreview(sub, expect);
        }
        finally { Directory.Delete(home, recursive: true); }

        var first = new FileItem(@"C:\A.txt", "A.txt", false, 2048, DateTime.UnixEpoch);
        var second = new FileItem(@"C:\B.csv", "B.csv", false, 64, DateTime.UnixEpoch.AddDays(1));
        var dir = new FileItem(@"C:\Z", "Z", true, 0, DateTime.UnixEpoch);
        FileItem[] original = [second, dir, first];
        foreach (string key in new[] { "Name", "Type", "Modified", "Size" })
        {
            bool aFirst = key is "Name" or "Modified";
            expect(FileBrowser.Filter(original, "", key, false, default).SequenceEqual([dir, aFirst ? first : second, aFirst ? second : first]) &&
                FileBrowser.Filter(original, "", key, true, default).SequenceEqual([dir, aFirst ? second : first, aFirst ? first : second]),
                "folders stay first when sorting " + key + " in either direction");
        }
        expect(original.SequenceEqual([second, dir, first]), "filtering does not reorder the original snapshot");
    }

    private static void CheckDirectoryFormats(Action<bool, string> expect)
    {
        const string leaf = "Sample folder ✓";
        const ulong index = 0x1020304050607080;
        long created = DateTime.UnixEpoch.ToFileTimeUtc();
        var id = Guid.NewGuid();
        var compact = LocalFileId.FromIndex(index, created);
        expect(new LocalFileId(42, id, false).DirectoryClass == 19 &&
            new LocalFileId(42, compact, true).DirectoryClass == 10 && LocalFileId.FatVolume("exFAT") &&
            LocalFileId.FatVolume("FAT32") && !LocalFileId.FatVolume("ReFS") && !LocalFileId.FatVolume("NTFS"),
            "use compact directory entries only on confirmed FAT volumes");
        expect(compact != Guid.Empty && LocalFileId.FromIndex(0, created) == Guid.Empty &&
            LocalFileId.FromIndex(index, created + 1) != compact && LocalFileId.FromIndex(index + 1, created) != compact,
            "distinguish reused FAT directory slots and reject zero child IDs");
        foreach (bool legacy in new[] { true, false })
        {
            int header = legacy ? 104 : 88;
            byte[] bytes = new byte[header + leaf.Length * 2];
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(8), created);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(24), created + 1000);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(56), (int)FileAttributes.Directory);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(60), leaf.Length * 2);
            if (legacy) BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(96), index);
            else id.TryWriteBytes(bytes.AsSpan(72));
            Encoding.Unicode.GetBytes(leaf, bytes.AsSpan(header));
            expect(FileInventory.TryEntry(bytes, legacy, out var row, out var name) &&
                name.SequenceEqual(leaf.AsSpan()) && row.Id == (legacy ? compact : id) &&
                row.Attributes == FileAttributes.Directory && row.Modified == created + 1000,
                "decode Unicode name, metadata and identity together");
            expect(!FileInventory.TryEntry(bytes.AsSpan(0, bytes.Length - 1), legacy, out _, out _) &&
                !FileInventory.TryEntry(bytes.AsSpan(0, 81), legacy, out _, out _), "reject truncated directory entries");
            BinaryPrimitives.WriteInt32LittleEndian(bytes, header);
            expect(!FileInventory.TryEntry(bytes, legacy, out _, out _), "reject overlapping directory entries");
        }
    }

    private static void CheckPreview(string bin, Action<bool, string> expect)
    {
        string path = Path.Join(bin, "nested.txt");
        FileItem Item(string name) => FileBrowser.Read(bin, default).Items.Single(i => i.Name == name);
        var row = Item("nested.txt");
        expect(FileBrowser.IsCurrent(row) && FileBrowser.Preview(row, default) == "fixture",
            "a manually browsed bin file supports verified opening and preview");
        var search = new SearchFile(bin, path, row.ModifiedUtc, row.Size) { FileId = row.FileId, Volume = row.Volume };
        var scope = new SearchFolders { Roots = [bin], ContentRoots = [bin] };
        expect(!FileInventory.IsCurrent(search, [bin]) && FileText.Read(search, scope, default) == null,
            "preview does not change search exclusions or grant content-search access");
        expect(Throws<OperationCanceledException>(() => FileBrowser.Preview(row, new CancellationToken(true))),
            "cancelled previews never publish results");
        foreach (var stale in new[] { row with { Volume = row.Volume + 1 }, row with { FileId = Guid.Empty },
            row with { Size = row.Size + 1 }, row with { Name = "elsewhere.txt" },
            row with { ModifiedUtc = row.ModifiedUtc.AddMinutes(1) } })
            expect(!FileBrowser.IsCurrent(stale) && FileBrowser.Preview(stale, default) == null,
                "opening and preview revalidate the same identity");
        foreach (string name in new[] { "secret.txt", ".env", "launch.exe", "keys.json" })
        {
            File.WriteAllText(Path.Join(bin, name), "synthetic");
            expect(FileBrowser.Preview(Item(name), default) == null, "preserve sensitive and unsupported type exclusions");
        }
        File.WriteAllText(Path.Join(bin, "large.txt"), new string('x', FileText.MaxBytes + 1));
        expect(FileBrowser.Preview(Item("large.txt"), default) == null, "oversized previews are bounded");
        using (var archive = ZipFile.Open(Path.Join(bin, "example.docx"), ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("word/document.xml").Open()))
            writer.Write("<w:p xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:t>Sample</w:t></w:p>");
        expect(FileBrowser.Preview(Item("example.docx"), default) == "Sample", "preview uses the bounded document decoder");

        File.Move(path, path + ".old");
        File.WriteAllText(path, "changed");
        File.SetLastWriteTimeUtc(path, row.ModifiedUtc);
        expect(!FileBrowser.IsCurrent(row) && FileBrowser.Preview(row, default) == null,
            "replacing a file with matching size and time invalidates the selection");
        if (CreateHardLinkW(Path.Join(bin, "alias.txt"), path, 0))
        {
            var alias = Item("alias.txt");
            expect(!FileBrowser.IsCurrent(alias) && FileBrowser.Preview(alias, default) == null,
                "a hard-linked file cannot bypass preview checks");
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string name, string existing, nint security);

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return true; }
        return false;
    }
}
