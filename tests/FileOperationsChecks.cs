using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Daybreak;

internal static class FileOperationsChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        static FileItem Pick(string path) =>
            FileBrowser.Read(Path.GetDirectoryName(path)!, CancellationToken.None).Items.Single(i => i.Path == path);

        static bool Rejected(Func<string> action)
        {
            try { action(); return false; }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or
                UnauthorizedAccessException) { return true; }
        }

        string home = Directory.CreateDirectory(Path.Join(folder, "operations-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string source = FileOperations.CreateFolder(home, "Source");
            string other = FileOperations.CreateFolder(home, "Other");
            string empty = FileOperations.CreateFolder(source, "Empty");
            expect(Directory.Exists(empty) && Rejected(() => FileOperations.CreateFolder(source, "Empty")),
                "folder creation is exclusive");
            foreach (string name in new[] { "", ".", "..", " ", "NUL", "COM1.txt", "LPT²", "con .log", @"a\b",
                "../escaped", "stream:other", "bad*", "bad.", "bad ", new string('x', 256) })
                expect(Rejected(() => FileOperations.CreateFolder(source, name)), "only one valid child name is accepted");
            foreach (string path in new[] { "..", "X:relative", @"\\server\share", @"\\?\C:\", Path.Join(source, "..") })
                expect(Rejected(() => FileOperations.CreateFolder(path, "Test")), "reject nonlocal or ambiguous parents");

            string pathA = Path.Join(source, "résumé.txt");
            File.WriteAllText(pathA, "alpha");
            var original = Pick(pathA);
            string pathB = FileOperations.Copy(original, other);
            expect(pathB == Path.Join(other, original.Name) && File.ReadAllText(pathB) == "alpha" &&
                File.ReadAllText(pathA) == "alpha", "copy keeps the source and the Unicode name");
            File.WriteAllText(pathB, "keep");
            expect(Rejected(() => FileOperations.Copy(original, other)) &&
                Rejected(() => FileOperations.Move(original, other)) &&
                Rejected(() => FileOperations.Rename(original, "Empty")) &&
                File.ReadAllText(pathB) == "keep" && File.ReadAllText(pathA) == "alpha" && Directory.Exists(empty),
                "conflicting targets survive copy, move and rename");
            expect(Rejected(() => FileOperations.Rename(original, @"..\other.txt")) &&
                Rejected(() => FileOperations.Rename(original, "NUL.txt")) &&
                Rejected(() => FileOperations.Move(original, Path.Join(source, "Missing"))),
                "no path injection or implicit destination creation");
            expect(Rejected(() => FileOperations.Move(original, (pathA[0] == 'Z' ? "Y" : "Z") + @":\Other")),
                "cross-drive moves are rejected before probing another drive");
            foreach (var changed in new[] { original with { Volume = original.Volume + 1 },
                original with { FileId = Guid.Empty }, original with { Name = "Elsewhere" },
                original with { IsFolder = true }, original with { Size = original.Size + 1 },
                original with { ModifiedUtc = original.ModifiedUtc.AddMinutes(1) } })
                expect(Rejected(() => FileOperations.Rename(changed, "wrong")), "verify the whole source row");
            using (File.Open(pathA, FileMode.Open, FileAccess.Read, FileShare.None))
                expect(Rejected(() => FileOperations.Rename(original, "locked")), "an exclusive lock blocks rename");
            try
            {
                File.SetAttributes(pathA, FileAttributes.ReadOnly);
                expect(Rejected(() => FileOperations.Rename(original, "readonly")), "do not rename read-only files");
                File.SetAttributes(pathA, FileAttributes.Hidden);
                expect(Rejected(() => FileOperations.Rename(original, "hidden")), "recheck current attributes");
            }
            finally { File.SetAttributes(pathA, FileAttributes.Normal); }

            string renamed = FileOperations.Rename(original, "Accepted ✓.txt");
            expect(!File.Exists(pathA) && Pick(renamed).FileId == original.FileId &&
                Rejected(() => FileOperations.Move(original, other)), "rename preserves identity and retires the old path");
            File.WriteAllText(pathA, "bravo");
            File.SetLastWriteTimeUtc(pathA, original.ModifiedUtc);
            expect(Rejected(() => FileOperations.Copy(original, empty)) &&
                Rejected(() => FileOperations.Move(original, empty)) &&
                Rejected(() => FileOperations.Rename(original, "wrong")) &&
                File.ReadAllText(pathA) == "bravo" && !Directory.EnumerateFileSystemEntries(empty).Any(),
                "a replacement matching size and timestamp cannot inherit pending actions");
            string moved = FileOperations.Move(Pick(renamed), other);
            expect(!File.Exists(renamed) && Pick(moved).FileId == original.FileId && File.ReadAllText(moved) == "alpha",
                "same-drive move relocates the verified file");

            var directory = Pick(source);
            expect(Rejected(() => FileOperations.Copy(directory, other)) &&
                Rejected(() => FileOperations.Move(directory, empty)), "no recursive copy or move into a descendant");
            var renamedFolder = FileOperations.Rename(directory, "Renamed");
            var movedFolder = FileOperations.Move(Pick(renamedFolder), other);
            expect(!Directory.Exists(source) && !Directory.Exists(renamedFolder) &&
                Pick(movedFolder).FileId == directory.FileId && File.ReadAllText(Path.Join(movedFolder, original.Name)) == "bravo",
                "folder rename and move preserve descendants");

            // Developer Mode or the symlink privilege may be absent on the runner.
            string link = Path.Join(home, "Link");
            try { Directory.CreateSymbolicLink(link, other); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return; }
            try
            {
                expect(Rejected(() => FileOperations.CreateFolder(link, "Outside")) &&
                    !Directory.Exists(Path.Join(other, "Outside")), "a linked destination is never traversed");
            }
            finally { Directory.Delete(link); }
        }
        finally { Directory.Delete(home, recursive: true); }
    }
}
