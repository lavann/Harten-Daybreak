using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Daybreak;

internal static class FileInventoryChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        string home = Directory.CreateDirectory(Path.Combine(folder, "inventory-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string root = Directory.CreateDirectory(Path.Combine(home, "Selected files")).FullName;
            string sibling = Directory.CreateDirectory(root + " elsewhere").FullName;
            string docs = Directory.CreateDirectory(Path.Combine(root, "Reports")).FullName;
            string blocked = Directory.CreateDirectory(Path.Combine(root, "Drafts")).FullName;
            string nested = Directory.CreateDirectory(Path.Combine(blocked, "Working")).FullName;
            string path = Path.Combine(docs, "Sample résumé.txt");
            File.WriteAllText(path, "123");
            var time = DateTime.UnixEpoch.AddYears(50);
            File.SetLastWriteTimeUtc(path, time);
            File.WriteAllText(Path.Combine(sibling, "other.txt"), "123");
            File.WriteAllText(Path.Combine(nested, "draft.txt"), "");
            string hidden = Path.Combine(root, "hidden.txt");
            File.WriteAllText(hidden, "");
            File.SetAttributes(hidden, FileAttributes.Hidden);
            File.WriteAllText(Path.Combine(root, ".env"), "");
            foreach (var ignored in new[] { ".git", "BUILD", "node_modules", "vendor", "obj", "bin" })
            {
                string directory = Directory.CreateDirectory(Path.Combine(root, ignored)).FullName;
                File.WriteAllText(Path.Combine(directory, "ignored.txt"), "");
            }

            expect(FileInventory.SafeRoot(root) && FileInventory.SafeRoot(root + "\\") &&
                !FileInventory.SafeRoot(path), "inventory accepts only folders");
            foreach (string bad in new[] { "", "..", @"C:\", @"C:relative", @"\\server\share", @"\\?\C:\example",
                Path.Combine(root, "..", "other"), Path.Combine(root, "NUL"), root + ":stream", root + ".", root + " " })
                expect(!FileInventory.SafeRoot(bad), "reject remote, device, drive-wide and ambiguous roots");
            foreach (var attributes in new[] { FileAttributes.Hidden, FileAttributes.System, FileAttributes.ReparsePoint,
                FileAttributes.Offline, (FileAttributes)0x40000, (FileAttributes)0x400000, (FileAttributes)0x100000 })
                expect(FileInventory.ExcludedAttributes(attributes | FileAttributes.Directory),
                    "never enter linked, hidden, system or recall-on-access directories");

            var result = FileInventory.Scan([root, root + "\\", docs], CancellationToken.None, [blocked.ToUpperInvariant()]);
            expect(result.Files.Count == 1 && result.Skipped == 0 && !result.Truncated && result.Excluded == 9,
                "overlap deduplication, subtree exclusions and deliberate skip counts");
            var file = result.Files.Single();
            expect(file.Root == docs && file.FullPath == path && file.Name == "Sample résumé.txt" &&
                file.Size == 3 && file.Modified == new DateTimeOffset(time), "canonical name, root and metadata");
            expect(FileInventory.IsCurrent(file, [root, docs]) && FileInventory.IsCurrent(file, [docs.ToUpperInvariant()]),
                "revalidate the selected volume, file ID, location, size and time");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                expect(FileInventory.Scan([docs], CancellationToken.None).Files.Count == 1,
                    "index names and metadata even when content access is blocked");
            expect(!FileInventory.IsCurrent(file, [root]) && !FileInventory.IsCurrent(file, [docs], [docs]),
                "root removal and new exclusions revoke actions");
            var fromParent = FileInventory.Scan([root], CancellationToken.None).Files.Single(f => f.Name == file.Name);
            expect(!FileInventory.IsCurrent(fromParent, [root], [docs.ToUpperInvariant()]) &&
                FileInventory.IsCurrent(fromParent, [root], [blocked]), "recheck excluded subtrees without blocking siblings");
            expect(!FileInventory.IsCurrent(new SearchFile(docs, path, file.Modified, file.Size), [docs]) &&
                !FileInventory.IsCurrent(file with { FileId = Guid.Empty }, [docs]) &&
                !FileInventory.IsCurrent(file with { Volume = file.Volume + 1 }, [docs]), "reject forged or unverified rows");
            expect(!FileInventory.IsCurrent(file with { FullPath = path + ":ads" }, [docs]) &&
                !FileInventory.IsCurrent(file with { FullPath = Path.Combine(docs, "..", "Reports", file.Name) }, [docs]) &&
                !FileInventory.IsCurrent(file with { Root = root, FullPath = Path.Combine(sibling, "other.txt") }, [root]),
                "reject alternate streams, traversal and sibling-prefix traps");

            File.SetAttributes(path, FileAttributes.Hidden);
            expect(!FileInventory.IsCurrent(file, [docs]), "recheck current file attributes before opening");
            File.SetAttributes(path, FileAttributes.Normal);
            File.SetLastWriteTimeUtc(path, time.AddMinutes(1));
            expect(!FileInventory.IsCurrent(file, [docs]), "reject modified file");
            File.Move(path, path + ".previous");
            expect(!FileInventory.IsCurrent(file, [docs]), "reject disappeared file");
            File.WriteAllText(path, "456");
            File.SetLastWriteTimeUtc(path, time);
            expect(!FileInventory.IsCurrent(file, [docs]), "reject a replacement with the same length and modification time");
            var errors = FileInventory.Scan([sibling, Path.Combine(home, "missing")], CancellationToken.None);
            expect(errors.Files.Count == 1 && errors.Skipped == 1 && errors.Excluded == 0,
                "a missing root does not lose other results or count as an intentional exclusion");
            var denied = FileInventory.Scan([root, nested], CancellationToken.None, [blocked]);
            expect(!denied.Files.Any(f => f.Name == "draft.txt"), "an overlapping root cannot bypass an excluded ancestor");
            expect(FileInventory.Scan([root], CancellationToken.None, [".."]).Files.Count == 0,
                "malformed exclusions fail closed");
            expect(FileInventory.Scan([root], CancellationToken.None, Enumerable.Repeat(blocked, 129).ToArray())
                is { Files.Count: 0, Skipped: 1 }, "never silently drop exclusions beyond the configured limit");

            string deep = Directory.CreateDirectory(Path.Combine(home, "Depth")).FullName;
            string last = deep;
            for (int i = 0; i < FileInventory.MaxDepth; i++)
                last = Directory.CreateDirectory(Path.Combine(last, "s")).FullName;
            File.WriteAllText(Path.Combine(last, "included.txt"), "");
            string extra = Directory.CreateDirectory(Path.Combine(last, "s")).FullName;
            File.WriteAllText(Path.Combine(extra, "beyond.txt"), "");
            var limited = FileInventory.Scan([deep], CancellationToken.None);
            expect(limited.Truncated && limited.Files is [{ Name: "included.txt" }], "explicit truncation at depth limit");

            string large = Directory.CreateDirectory(Path.Combine(home, "Large")).FullName;
            for (int i = 0; i < 180; i++) File.WriteAllText(Path.Combine(large, $"synthetic-{i:000}.txt"), "");
            var fair = FileInventory.ScanBounded([large, sibling], CancellationToken.None, null, 160);
            expect(fair.Truncated && fair.Files.Count == 160 && fair.Files.Any(f => f.Root == sibling) &&
                fair.Files.Select(f => f.FullPath).Distinct().Count() == 160,
                "a large flat directory yields to other selected roots before the cap");
            expect(!FileInventory.ScanBounded([sibling], CancellationToken.None, null, 1).Truncated,
                "an exact fit is complete");
            bool cancelled = false;
            try { FileInventory.Scan([large], new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            expect(cancelled, "cancelled searches do not publish partial results");
        }
        finally { Directory.Delete(home, recursive: true); }
    }
}
