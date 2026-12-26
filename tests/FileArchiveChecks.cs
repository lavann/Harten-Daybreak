using System;
using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace Daybreak;

internal static class FileArchiveChecks
{
    private sealed class CancelAfterStart(CancellationTokenSource source) : IProgress<string>
    {
        public void Report(string value) => source.Cancel();
    }

    internal static void Run(string folder, Action<bool, string> expect)
    {
        if (!OperatingSystem.IsWindows()) return;
        string root = Directory.CreateDirectory(Path.Join(folder, "archives-" + Guid.NewGuid().ToString("N"))).FullName;
        string At(string path) => Path.Join(root, path);
        static bool Reject(Action action)
        {
            try { action(); return false; }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or
                UnauthorizedAccessException or ArgumentException or NotSupportedException) { return true; }
        }
        bool Clean() => !Directory.EnumerateFileSystemEntries(root, ".daybreak-*").Any();
        FileItem Zip(params string[] entries)
        {
            string path = At(Guid.NewGuid().ToString("N") + ".zip");
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
                foreach (string name in entries)
                {
                    var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
                    if (name == "link") entry.ExternalAttributes = unchecked((int)0xA1FF0000);
                    using var stream = entry.Open();
                    stream.Write("example content"u8);
                }
            return FileOperations.Pick(path);
        }
        try
        {
            string photo = At("Colour cards");
            Directory.CreateDirectory(Path.Join(photo, "Empty"));
            File.WriteAllText(Path.Join(photo, "café.txt"), "Colours");
            File.WriteAllText(At("Index.txt"), "Page one");
            var first = FileBrowser.Read(root, default).Items.Single(i => i.Path == photo);
            var second = FileOperations.Pick(At("Index.txt"));
            var zip = FileArchive.Create([first, second], root, "Samples", default);
            expect(zip.Name == "Samples.zip" && FileBrowser.IsCurrent(zip) && FileArchive.CanExtract(zip) &&
                FileArchive.FolderName(zip) == "Samples" && !FileArchive.CanExtract(second), "new verified ZIP and suggested folder");
            var preview = FileArchive.Preview(zip, default);
            expect(preview.Contains(@"Colour cards\café.txt") && preview.Contains("Index.txt") &&
                !preview.Contains("Page one"), "archive preview lists names only");
            var output = FileArchive.Extract(zip, root, "Restored", default);
            expect(output.IsFolder && FileBrowser.IsCurrent(output) &&
                File.ReadAllText(Path.Join(output.Path, "Index.txt")) == "Page one" &&
                File.ReadAllText(Path.Join(output.Path, "Colour cards", "café.txt")) == "Colours" &&
                Directory.Exists(Path.Join(output.Path, "Colour cards", "Empty")), "multi-item ZIP restores Unicode and empty folders");
            expect(Reject(() => FileArchive.Create([second], root, "Samples.zip", default)) &&
                Reject(() => FileArchive.Extract(zip, root, "Restored", default)) &&
                Reject(() => FileArchive.Create([first], photo, "Nested", default)) &&
                Reject(() => FileArchive.Create([second], root, "..\\escape", default)) &&
                Reject(() => FileArchive.Extract(zip, root, "NUL", default)) && Clean(),
                "archive destinations are exclusive local leaf names outside the selection");
            expect(Reject(() => FileArchive.Create([first, first], root, "Repeated", default)) &&
                Reject(() => FileArchive.Create([second with { FileId = Guid.Empty }], root, "Changed", default)) &&
                Reject(() => FileArchive.Extract(zip with { FileId = Guid.NewGuid() }, root, "Wrong", default)) && Clean(),
                "duplicate or stale input identities leave no partial results");

            foreach (var name in new[] { "../escape", @"..\escape", "/absolute", @"\\shared\item", @"D:\file", "v:stream",
                "con.txt", "a//name", "folder/name.", "trailing ", "link", "folder/../alias", "trick\u202Etxt",
                string.Concat(Enumerable.Repeat("a/", 34)) + "file" })
            {
                var bad = Zip("First/ok", name);
                expect(Reject(() => FileArchive.Extract(bad, root, "Bad", default)) &&
                    !Directory.Exists(At("Bad")) && !File.Exists(At("escape")) && Clean(), "reject unsafe archive name or link");
            }
            expect(Reject(() => FileArchive.Extract(Zip("Entry", "entry"), root, "Alias", default)) &&
                Reject(() => FileArchive.Extract(Zip("file", "file/child"), root, "Conflict", default)) && Clean(),
                "case aliases and file/directory conflicts abort atomically");

            var corrupt = Zip("damaged.txt");
            byte[] bytes = File.ReadAllBytes(corrupt.Path);
            int offset = bytes.AsSpan().IndexOf("example content"u8);
            bytes[offset] ^= 1;
            File.WriteAllBytes(corrupt.Path, bytes);
            expect(Reject(() => FileArchive.Extract(FileOperations.Pick(corrupt.Path), root, "Damaged", default)) &&
                !Directory.Exists(At("Damaged")) && Clean(), "CRC failure rolls back staged extraction");
            var oversized = Zip("tiny");
            bytes = File.ReadAllBytes(oversized.Path);
            int central = bytes.AsSpan().IndexOf("PK\x01\x02"u8);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(central + 24), (1u << 30) + 1);
            File.WriteAllBytes(oversized.Path, bytes);
            expect(Reject(() => FileArchive.Preview(FileOperations.Pick(oversized.Path), default)),
                "declared size limits apply to previews before unpacking");
            using (var stop = new CancellationTokenSource())
            {
                bool cancelled = false;
                try { FileArchive.Extract(zip, root, "Cancel", stop.Token, new CancelAfterStart(stop)); }
                catch (OperationCanceledException) { cancelled = true; }
                expect(cancelled && !Directory.Exists(At("Cancel")) && Clean(), "cancel extraction without publishing files");
            }
            using (var stop = new CancellationTokenSource())
            {
                bool cancelled = false;
                try { FileArchive.Create([first, second], root, "Cancel", stop.Token, new CancelAfterStart(stop)); }
                catch (OperationCanceledException) { cancelled = true; }
                expect(cancelled && !File.Exists(At("Cancel.zip")) && Clean(), "cancel compression without publishing a ZIP");
            }

            foreach (string suffix in new[] { ".tar", ".tar.gz", ".tgz" })
            {
                string name = At("sample" + suffix);
                using (var file = File.Create(name))
                using (var compressed = suffix == ".tar" ? null : new GZipStream(file, CompressionMode.Compress))
                using (var writer = new TarWriter((Stream?)compressed ?? file))
                {
                    using var data = new MemoryStream("sample"u8.ToArray());
                    writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "./Notes/demo.txt") { DataStream = data });
                }
                var item = FileOperations.Pick(name);
                var restored = FileArchive.Extract(item, root, "extracted" + suffix, default);
                expect(FileArchive.FolderName(item) == "sample" && FileArchive.Preview(item, default).Contains("demo.txt") &&
                    File.ReadAllText(Path.Join(restored.Path, "Notes", "demo.txt")) == "sample", "TAR and compressed TAR roundtrip");
            }
            using (var writer = new TarWriter(File.Create(At("link.tar"))))
                writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "test") { LinkName = "../Index.txt" });
            expect(Reject(() => FileArchive.Extract(FileOperations.Pick(At("link.tar")), root, "Linked", default)) &&
                Clean() && File.ReadAllText(second.Path) == "Page one", "TAR symlink rejection and unchanged target");
            var tar = File.ReadAllBytes(At("sample.tar"));
            tar[0] ^= 1;
            File.WriteAllBytes(At("damaged.tar"), tar);
            expect(Reject(() => FileArchive.Preview(FileOperations.Pick(At("damaged.tar")), default)),
                "corrupt TAR checksums cannot select an unexpected filename");
            "00000400000\0"u8.CopyTo(tar.AsSpan(124));
            tar.AsSpan(148, 8).Fill(32);
            string sum = Convert.ToString(tar.Take(512).Sum(b => b), 8).PadLeft(6, '0') + "\0 ";
            Encoding.ASCII.GetBytes(sum).CopyTo(tar, 148);
            File.WriteAllBytes(At("oversized.tar"), tar);
            expect(Reject(() => FileArchive.Preview(FileOperations.Pick(At("oversized.tar")), default)),
                "PAX metadata over 64 KiB is refused before the parser allocates the payload");
            File.WriteAllText(At("other.7z"), "not an archive");
            var helper = FileOperations.Pick(At("other.7z"));
            expect(FileArchive.RequiresHelper(helper) && Reject(() => FileArchive.Preview(helper, default)),
                "invalid system archive headers fail before launching a helper");

            if (new DriveInfo(root[..3]).DriveFormat == "NTFS")
            {
                const string zone = "[ZoneTransfer]\r\nZoneId=3\r\n";
                File.WriteAllText(zip.Path + ":Zone.Identifier", zone);
                var origin = FileArchive.Extract(FileOperations.Pick(zip.Path), root, "Marked", default);
                expect(File.ReadAllText(Path.Join(origin.Path, "Index.txt") + ":Zone.Identifier") == zone &&
                    File.ReadAllText(Path.Join(origin.Path, "Colour cards", "café.txt") + ":Zone.Identifier") == zone,
                    "preserve attachment zones on every extracted file");
                var repacked = FileArchive.Create([FileOperations.Pick(Path.Join(origin.Path, "Index.txt"))],
                    root, "Repacked", default);
                expect(File.Exists(repacked.Path + ":Zone.Identifier"), "a ZIP of marked files remains marked");
            }
        }
        finally { Directory.Delete(root, true); }
    }
}
