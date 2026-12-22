using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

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
            string sourceFile = Path.Combine(code, "readme.txt");
            string nestedFile = Path.Combine(child, "draft.txt");
            string siblingFile = Path.Combine(codecs, "sample.txt");
            expect(first.ContentRoots.Length == 0 && first.ContentExcluded.Length == 0 &&
                   first.ContentState(docs) == false && !first.AllowsContent(sourceFile),
                "Documents defaults to name search only");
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
            expect(!siblings.CanSelectContent(docs) && Rejected(() => siblings.SelectContent(docs, true)) &&
                   Rejected(() => siblings.SelectContent(more, true)) && Rejected(() => except.SelectContent(code, true)),
                "a mixed ancestor and excluded or unrelated folders cannot opt into contents");
            var one = siblings.SelectContent(code, true);
            expect(one.ContentState(code) == true && one.ContentState(docs) == null &&
                   one.ContentState(child) == true && one.ContentState(codecs) == false &&
                   one.AllowsContent(sourceFile) && one.AllowsContent(nestedFile) && !one.AllowsContent(siblingFile),
                "one selected content branch stays distinct from siblings and marks its ancestor mixed");
            expect(one.AllowsContent(nestedFile.ToUpperInvariant().Replace('\\','/')) &&
                   !one.AllowsContent(code) && !one.AllowsContent(sourceFile + "\\") &&
                   !one.AllowsContent(Path.Combine(code, "..", "not-allowed.txt")) &&
                   !one.AllowsContent(sourceFile + ":stream") && !one.AllowsContent(@"\\server\share\readme.txt"),
                "content permission requires a valid file path strictly below a selected root");
            var wider = one.Select(docs, true);
            expect(wider.Roots.SequenceEqual([docs]) && wider.ContentRoots.SequenceEqual([code]) &&
                   !wider.AllowsContent(siblingFile) && !wider.AllowsContent(Path.Combine(docs, "new.txt")),
                "adding a parent for names never widens content access");
            var content = first.SelectContent(docs, true);
            var skipText = content.SelectContent(code, false);
            expect(skipText.State(code) == true && skipText.ContentState(docs) == null &&
                   skipText.ContentState(code) == false && !skipText.AllowsContent(nestedFile) &&
                   skipText.AllowsContent(siblingFile) && Rejected(() => skipText.SelectContent(child, true)),
                "content exclusion leaves file names on without leaking through to nested files");
            var skipNames = content.Select(code, false);
            var namesBack = skipNames.Select(code, true);
            expect(!skipNames.AllowsContent(sourceFile) && !skipNames.AllowsContent(nestedFile) &&
                   namesBack.State(code) == true && !namesBack.AllowsContent(sourceFile) &&
                   namesBack.SelectContent(code, true).AllowsContent(nestedFile),
                "restoring a name exclusion requires separate consent to resume reading contents");
            expect(!one.Select(code, false).Select(code, true).AllowsContent(sourceFile) &&
                   !one.Select(docs, false).Select(docs, true).AllowsContent(sourceFile) &&
                   !content.NamesOnly(docs).AllowsContent(sourceFile) &&
                   content.NamesOnly().ContentRoots.Length == 0 && skipText.NamesOnly().ContentExcluded.Length == 0,
                "removing an included root, clearing or restoring Documents removes obsolete grants");
            cleared.Save(root);
            expect(Reload().Roots.Length == 0, "explicitly saved empty list remains empty across restarts");
            expect(Rejected(() => first.Save(root)), "stale first-run selection cannot overwrite explicit empty preferences");

            string variants = char.ToLowerInvariant(docs[0]) + docs[1..].Replace('\\', '/') + "/";
            var draft = Reload() with { Roots = [variants, more], Excluded = [code] };
            draft.Save(root);
            var saved = Reload();
            expect(saved.Roots.SequenceEqual([docs, more]) && saved.Excluded.SequenceEqual([code]),
                "drive, separators and trailing slash normalised on save");
            string v1 = File.ReadAllText(file);
            expect(v1.Contains("\"Version\":1") && !v1.Contains("Content") && !saved.AllowsContent(siblingFile),
                "legacy v1 preferences never grant content access");
            saved.SelectContent(docs, true).Save(root);
            var withText = Reload();
            string v2 = File.ReadAllText(file);
            expect(v2.Contains("\"Version\":2") && withText.ContentRoots.SequenceEqual([docs]) &&
                   withText.ContentExcluded.SequenceEqual([code]) && withText.AllowsContent(siblingFile) &&
                   !withText.AllowsContent(nestedFile) && !withText.Select(code, true).AllowsContent(nestedFile),
                "content opt-in persists as v2 and protects pre-existing name exclusions");
            expect(Rejected(() => saved.Save(root)) && File.ReadAllText(file) == v2,
                "v1 editor cannot erase content choices made after opening");
            foreach (var invalid in new[]
            {
                withText with { ContentRoots = null! }, withText with { ContentExcluded = null! },
                withText with { ContentRoots = [code] }, withText with { ContentRoots = [docs, codecs] },
                withText with { ContentRoots = [docs, variants] }, withText with { ContentRoots = [root] },
                withText with { ContentExcluded = [docs] }, withText with { ContentExcluded = [more] },
                withText with { ContentExcluded = [code, child] }, withText with { ContentRoots = [] }
            })
                expect(Rejected(() => invalid.Save(root)) && File.ReadAllText(file) == v2,
                    "invalid content scope cannot replace a valid selection");
            foreach (string bad in new[]
            {
                v2.Replace("\"Version\":2", "\"Version\":1"),
                v1.Replace("\"Version\":1", "\"Version\":2"),
                v2.Replace("\"Version\":2", "\"Version\":3"),
                v2.Replace("\"ContentExcluded\"", "\"ContentRoots\""),
                JsonSerializer.Serialize(new { Version = 2, Revision = Guid.NewGuid(), Roots = new[] { docs },
                    Excluded = new[] { code }, ContentRoots = new[] { code }, ContentExcluded = Array.Empty<string>() })
            })
            {
                File.WriteAllText(file, bad);
                expect(Rejected(() => Reload()) && Rejected(() => withText.Save(root)) && File.ReadAllText(file) == bad,
                    "malformed, ambiguous and incompatible content preferences fail closed");
            }
            File.WriteAllText(file, v2);
            withText.SelectContent(docs, false).Save(root);
            saved = Reload();
            expect(!File.ReadAllText(file).Contains("Content") && !saved.AllowsContent(siblingFile) &&
                   Rejected(() => withText.Save(root)), "dropping the last content root restores v1 without stale re-enablement");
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
            var maxContent = full with { ContentRoots = roots, ContentExcluded = exclusions };
            expect(Rejected(() => (maxContent with { ContentRoots = [.. roots, docs] }).Save(root)) &&
                   Rejected(() => (maxContent with { ContentExcluded = [.. exclusions, Path.Combine(roots[0], "Extra")] }).Save(root)),
                "content roots and exclusions have independent limits");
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
