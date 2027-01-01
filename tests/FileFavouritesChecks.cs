using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal static class FileFavouritesChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        string root = Path.Combine(folder, "favourites-tests");
        string path = Path.Combine(root, "file-favourites.json");
        const string first = @"Q:\Offline\Résumé", second = @"R:\Sample\Delta";
        static bool Rejected(Action operation)
        {
            try { operation(); return false; }
            catch (Exception e) when (e is IOException or InvalidDataException) { return true; }
        }
        static string Document(params string[] paths) =>
            JsonSerializer.Serialize(new { Version = 1, Revision = Guid.NewGuid(), Paths = paths });

        var shares=new FileFavourites(null);
        shares.Toggle(@"\\example\share\Docs");
        expect(shares.Contains(@"\\EXAMPLE\Share\docs"),"pin network address without connecting");
        shares.Toggle(@"\\example\share\docs");
        expect(shares.Paths.Count==0,"unpin a share without touching it");
        var session = new FileFavourites(null);
        session.Toggle(first);
        session.Toggle("r:/Sample/Delta/");
        expect(session.Paths.SequenceEqual([first, second]) && session.Contains("q:/offline/résumé/") &&
            new FileFavourites(null).Paths.Count == 0, "session favourites stay private and normalise paths");
        session.Toggle(@"q:\OFFLINE\RÉSUMÉ");
        expect(session.Paths.SequenceEqual([second]), "case-insensitive favourite removal");
        foreach (var invalid in new[] { "", "relative", @"C:\NUL", @"\\example\IPC$", @"C:\..\here", null! })
            expect(!session.Contains(invalid) && Rejected(() => session.Toggle(invalid)) &&
                session.Paths.SequenceEqual([second]), "invalid favourite leaves the previous list intact");

        for (int i = 1; i < 32; i++) session.Toggle($@"X:\Example {i}");
        expect(session.Paths.Count == 32 && Rejected(() => session.Toggle(first)), "allow up to 32 favourites");
        session.Toggle(second);
        session.Toggle(first);
        expect(session.Paths.Count == 32 && session.Contains(first), "removal is still possible at capacity");

        try
        {
            var current = new FileFavourites(root);
            var staleNew = new FileFavourites(root);
            expect(!Directory.Exists(root) && current.Paths.Count == 0, "loading an absent list creates no files");
            current.Toggle(first);
            expect(Rejected(() => staleNew.Toggle(second)) && staleNew.Paths.Count == 0,
                "a stale first save cannot overwrite another window");
            var stale = new FileFavourites(root);
            current.Toggle("r:/Sample/Delta/");
            expect(Rejected(() => stale.Toggle(first)) && stale.Contains(first) &&
                new FileFavourites(root).Paths.SequenceEqual([first, second]),
                "a stale update cannot erase a newer favourite or alter its own displayed list");
            current.Toggle(second);
            expect(Rejected(() => stale.Toggle(first)), "revision detects changes followed by an undo");
            current.Toggle(second);
            string before = File.ReadAllText(path);
            using (var guard = new FileStream(path + ".lock", FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose))
                expect(Rejected(() => current.Toggle(first)) && File.ReadAllText(path) == before,
                    "an overlapping writer cannot replace the saved file");
            var time = File.GetLastWriteTimeUtc(path);
            string edit = before.Replace("Delta", "Gamma");
            File.WriteAllText(path, edit);
            File.SetLastWriteTimeUtc(path, time);
            expect(Rejected(() => current.Toggle(first)) && File.ReadAllText(path) == edit && current.Contains(first),
                "same-length external edits with the original timestamp are preserved");

            current = new FileFavourites(root);
            current.Toggle(first);
            current.Toggle(@"R:\Sample\Gamma");
            expect(new FileFavourites(root).Paths.Count == 0, "an empty list survives reopening");
            foreach (string invalid in new[]
            {
                "", "{", "null", "{}", "[]", Document("bad path"), Document(@"\\example\PIPE"),
                Document(first, "q:/offline/Résumé/"), Document([null!]), Document(first).Replace("\"Version\":1", "\"Version\":2"),
                Document(Enumerable.Range(0, 33).Select(i => $@"C:\Folder {i}").ToArray())
            })
            {
                File.WriteAllText(path, invalid);
                expect(Rejected(() => _ = new FileFavourites(root)) && Rejected(() => current.Toggle(first)) &&
                    File.ReadAllText(path) == invalid, "malformed or unsupported favourite data is never replaced");
            }
            File.Delete(path);
            expect(Rejected(() => current.Toggle(first)) && !Directory.EnumerateFileSystemEntries(root).Any(),
                "a deleted file stays deleted and the temporary files are gone");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(root)) Directory.Delete(root);
        }
    }
}
