using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class SearchFoldersChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        // Use only the runner's temporary folder, even for the Documents default.
        var created = new List<string>();
        string Make(string path)
        {
            created.Add(path);
            return Directory.CreateDirectory(path).FullName;
        }
        static bool Rejected(Action action)
        {
            try { action(); return false; }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { return true; }
        }

        string root = Make(Path.Combine(folder, "SearchFoldersFixture"));
        string file = Path.Combine(root, SearchFolders.FileName);
        string docs = Make(Path.Combine(root, "Documents"));
        string code = Make(Path.Combine(docs, "Code"));
        string codecs = Make(Path.Combine(docs, "Codecs"));
        string child = Path.Combine(code, "Nested");
        string more = Make(Path.Combine(root, "Examples"));
        SearchFolders Reload() => SearchFolders.Load(root, () => throw new InvalidOperationException("Unexpected default lookup."));
        try
        {
            var first = SearchFolders.Load(root, () => docs);
            expect(first.Roots.SequenceEqual([docs]) && first.Excluded.Length == 0 && !File.Exists(file),
                "first use selects available Documents without writing settings");
            expect(SearchFolders.Load(root, () => null).Roots.Length == 0 &&
                   SearchFolders.Load(root, () => Path.Combine(root, "Missing")).Roots.Length == 0 &&
                   SearchFolders.Load(root, () => @"\\server\share").Roots.Length == 0,
                "no fallback scan if Documents is unavailable or remote");
            expect(first.State(docs) == true && first.State(code) == true && first.State(child) == true,
                "selecting a root includes its subtree");
            var except = first.Select(code, false);
            expect(except.State(docs) == null && except.State(code) == false && except.State(child) == false &&
                   except.State(codecs) == true && except.Blocked(child) && !except.Blocked(code),
                "exclusions mark ancestors mixed and respect component boundaries");
            expect(Rejected(() => except.Select(child, true)), "cannot silently widen an excluded branch");
            expect(except.Select(code, true).State(docs) == true && except.Select(docs, true).Excluded.Length == 0,
                "reselecting an excluded branch or its mixed parent restores descendants");
            var cleared = except.Select(docs, false);
            expect(cleared.Roots.Length == 0 && cleared.Excluded.Length == 0 && first.State(code) == true,
                "clearing a mixed root removes exclusions without mutating the old selection");
            var siblings = cleared.Select(code, true).Select(codecs, true);
            expect(siblings.Roots.Length == 2 && siblings.State(docs) == null &&
                   siblings.Select(docs, true).Roots.SequenceEqual([docs]), "selecting a parent folds included children into it");
            cleared.Save(root);
            expect(Reload().Roots.Length == 0, "explicitly saved empty list remains empty across restarts");
            expect(Rejected(() => first.Save(root)), "stale first-run selection cannot overwrite explicit empty preferences");

            string variants = char.ToLowerInvariant(docs[0]) + docs[1..].Replace('\\', '/') + "/";
            var draft = Reload() with { Roots = [variants, more], Excluded = [code] };
            draft.Save(root);
            var saved = Reload();
            expect(saved.Roots.SequenceEqual([docs, more]) && saved.Excluded.SequenceEqual([code]),
                "drive, separators and trailing slash normalised on save");
            expect(Rejected(() => draft.Save(root)), "a newer revision blocks stale writes");
            byte[] original = File.ReadAllBytes(file);
            foreach (var bad in new[]
            {
                saved with { Roots = null! }, saved with { Excluded = null! }, saved with { Roots = [null!] },
                saved with { Roots = [docs, variants] }, saved with { Roots = [docs, code] },
                saved with { Roots = [code, docs] }, saved with { Excluded = [docs] },
                saved with { Excluded = [code, child] }, saved with { Excluded = [code, code.ToUpperInvariant()] },
                saved with { Excluded = [Path.Combine(root, "Other")] }
            })
                expect(Rejected(() => bad.Save(root)) && File.ReadAllBytes(file).SequenceEqual(original),
                    "invalid roots or overlapping exclusions leave preferences untouched");
            foreach (var path in new[] { @"C:\", "C:/", @"C:relative", @"\\server\share", @"\\?\C:\Documents",
                     @"C:\Example\..\Other", @"C:\Example\NUL", "https://example.invalid/" })
                expect(!SearchFolders.Canonical(path, out _), "reject drive roots and unsafe search paths");

            Directory.Delete(more);
            var offline = Reload();
            expect(offline.Roots.Contains(more), "missing search root survives loading");
            offline.Select(codecs, false).Save(root);
            expect(Reload().Roots.Contains(more) && !Directory.Exists(more), "save preserves a missing root without recreating it");
            var roots = Enumerable.Range(0, 32).Select(i => Make(Path.Combine(root, $"Folder-{i}"))).ToArray();
            var exclusions = Enumerable.Range(0, 128).Select(i => Path.Combine(roots[0], $"Except-{i}")).ToArray();
            (Reload() with { Roots = roots, Excluded = exclusions }).Save(root);
            var full = Reload();
            expect(full.Roots.Length == 32 && full.Excluded.Length == 128, "root and exclusion limits are inclusive");
            expect(Rejected(() => full.Select(docs, true)) && Rejected(() => full.Select(Path.Combine(roots[0], "Extra"), false)),
                "tree enforces root and exclusion limits");
            expect(Rejected(() => (full with { Roots = [.. roots, docs] }).Save(root)) &&
                   Rejected(() => (full with { Excluded = [.. exclusions, Path.Combine(roots[0], "Extra")] }).Save(root)),
                "save enforces both limits");
            foreach (string bad in new[] { "", "{", "null", "{}", new string('x', 1024 * 1024 + 1) })
            {
                File.WriteAllText(file, bad);
                expect(Rejected(() => Reload()) && Rejected(() => full.Save(root)) && File.ReadAllText(file) == bad,
                    "malformed or oversized settings cannot be replaced");
            }
            File.Delete(file);
            expect(Rejected(() => full.Save(root)) && !Directory.EnumerateFiles(root).Any(),
                "stale draft cannot recreate deleted preferences or leave temporary files");
        }
        finally
        {
            File.Delete(file);
            foreach (var path in created.AsEnumerable().Reverse())
                if (Directory.Exists(path)) Directory.Delete(path);
        }
    }
}
