using Microsoft.Win32.SafeHandles;
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Daybreak;

internal static class FileShareChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        const string share = @"\\example.invalid\Shared project";
        string child = share + @"\Design plans";
        expect(FileShares.Normalize("//example.invalid/Shared project/") == share &&
            FileShares.Normalize(child) == child && FileBrowser.Parent(child) == share &&
            FileBrowser.Parent(share) == null && FileShares.LabelFor(share) == "Shared project" &&
            FileShares.LabelFor(child) == "Design plans", "explicit UNC navigation stops at the share root");
        expect(FileShares.CombineMapping(@"Y:\", share) == share &&
            FileShares.CombineMapping(@"y:\Design plans\", share + "\\") == child,
            "mapped addresses retain the selected share identity");
        expect(!FileShares.IsShare(@"C:\Example") && !FileShares.IsShare(null) &&
            new FileItem(child, "Design plans", true, 0, DateTime.UtcNow).OnShare,
            "a share item is separate from local drives");
        var history = new FolderHistory();
        history.Visit(share);
        history.Visit(child);
        history.Previous();
        expect(history.Current == share && history.Forward == child,
            "back and forward work without probing a shared folder");
        foreach (string bad in new[] { @"\\", @"\\server", @"\\server\", @"\\.\pipe\test", @"\\?\UNC\server\public",
            @"\\bad@server\share", @"\\host:80\share", @"\\..\share", @"\\\bad\share", @"\\one\.",
            @"\\one\IPC$", @"\\one\pipe\x", @"\\one\MAILSLOT\x", @"\\one\share\NUL.txt", @"\\one\s\\x",
            @"\\one\share\folder.", @"\\one\share\..\other", @"\\one\share\name:stream", @"\\one\s\bad " })
            expect(Rejected(() => FileShares.Normalize(bad)), "reject invalid UNC addresses before any access");
        expect(Rejected(() => FileBrowser.Normalize(share)) && !FileInventory.SafeRoot(child) &&
            !WorkspaceTarget.AvailableFolder(child) && !new FileFavourites(null).Contains(child),
            "explicit share browsing cannot make network paths trusted by local-only features");
        var cancel = new CancellationToken(true);
        expect(Cancelled(() => FileBrowser.Browse(child, cancel)) &&
            Cancelled(() => FileShares.Copy([], child, cancel, null)),
            "already cancelled requests never access the network");

        // Exercise the native SMB-compatible directory record and copy path
        // against a disposable local fixture. Never open a network connection.
        string temp = Directory.CreateDirectory(Path.Combine(folder, "shares-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string source = Directory.CreateDirectory(Path.Join(temp, "Source")).FullName;
            string target = Directory.CreateDirectory(Path.Join(temp, "Target")).FullName;
            string nested = Directory.CreateDirectory(Path.Join(source, "Nested")).FullName;
            string path = Path.Join(source, "Example.txt");
            File.WriteAllText(path, "Local test");
            File.WriteAllText(Path.Join(nested, "Inside.txt"), "Nested test");
            using (var handle = DirectoryHandle(source, 1, FileShare.ReadWrite | FileShare.Delete,
                0, 3, 0x02000000, 0))
            {
                var listing = FileShares.ListPinned(handle, child, default);
                expect(!listing.Truncated && listing.Skipped == 0 && listing.Items.Length == 2 &&
                    listing.Items.All(row => row.OnShare && row.FileId != Guid.Empty) &&
                    listing.Items.Any(row => row.Path == child + @"\Example.txt" && row.Size == 10 && !row.IsFolder) &&
                    listing.Items.Any(row => row.Name == "Nested" && row.IsFolder),
                    "the network directory decoder returns names, sizes, kinds and stable identities");
            }
            var selected = FileBrowser.Read(source, default).Items;
            var copied = FileShares.Copy(selected, target, default, null);
            expect(copied.Length == 2 && File.ReadAllText(Path.Join(target, "Example.txt")) == "Local test" &&
                File.ReadAllText(Path.Join(target, "Nested", "Inside.txt")) == "Nested test",
                "the share transfer engine copies files and complete trees");
            File.WriteAllText(Path.Join(target, "Example.txt"), "Keep me");
            expect(Rejected(() => FileShares.Copy(selected, target, default, null)) &&
                File.ReadAllText(Path.Join(target, "Example.txt")) == "Keep me",
                "share copies never overwrite an existing destination");
            expect(Rejected(() => FileShares.Copy([FileOperations.Pick(source)], nested, default, null)),
                "reject a folder copied inside itself");
            var stale = selected.Single(row => !row.IsFolder);
            File.WriteAllText(path, "New length");
            expect(Rejected(() => FileShares.Copy([stale with { FileId = Guid.NewGuid() }], nested, default, null)) &&
                !File.Exists(Path.Join(nested, "Example.txt")), "never transfer a changed source");
        }
        finally { Directory.Delete(temp, true); }
    }

    private static bool Rejected(Action act)
    {
        try { act(); return false; }
        catch (Exception e) when (e is ArgumentException or IOException or InvalidOperationException) { return true; }
    }
    private static bool Cancelled(Action act)
    {
        try { act(); return false; }
        catch (OperationCanceledException) { return true; }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle DirectoryHandle(string path, uint access, FileShare share, nint security,
        uint disposition, uint flags, nint template);
}
