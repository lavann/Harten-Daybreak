using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

internal static class ContentIntegrationChecks
{
    internal static async Task Run(string folder, Action<bool, string> expect)
    {
        var root = Directory.CreateDirectory(Path.Combine(folder, "content-" + Guid.NewGuid().ToString("N"))).FullName;
        string docs = Directory.CreateDirectory(Path.Combine(root, "Docs")).FullName;
        string old = Directory.CreateDirectory(Path.Combine(docs, "Archive")).FullName;
        string first = Path.Combine(docs, "Lantern.txt"), second = Path.Combine(docs, "Notes.md"),
            third = Path.Combine(old, "Old.txt"), fourth = Path.Combine(root, "Outside.txt");
        try
        {
            foreach (var file in new[] { first, second, third, fourth })
                File.WriteAllText(file, "Fictional lantern story in a remote cabin.");
            using var cache = new FileSearchCache();
            var names = new SearchFolders { Roots = [root] };
            const string query = "lantern";
            var initial = await cache.FindAsync(names, query, 100, false, default);
            var none = await cache.FindContentsAsync(initial, names, query, 100, default);
            expect(none.Inspected == 0 && none.Hits.Count == 0, "names-only cache never searches text");
            var opted = names.SelectContent(docs, true).SelectContent(old, false);
            expect(!FileSearchCache.Same(names, opted) && !FileSearchCache.Same(opted, names.SelectContent(docs, true)),
                "opt-in and content exclusion changes invalidate a scope");
            var page = await cache.FindAsync(opted, query, 100, false, default);
            expect(page.Count == 4 && page.Matches.Total == 1 && page.Matches.Hits[0].Preview == null,
                "filename stage remains independent and contains no excerpt");
            var inside = await cache.FindContentsAsync(page, opted, query, 100, default);
            expect(inside.Inspected == 2 && inside.Total == 2 && inside.Hits.All(h => h.File.FullPath == first || h.File.FullPath == second),
                "content hits stay inside the opted-in subtree");
            var both = FileResults.Combine(page.Matches, inside);
            expect(both.Hits.Count == 2 && both.Hits[0].File.FullPath == first && both.Hits[0].Reason == "Name + text" &&
                both.Hits[1].Reason == "Contents" && both.Hits.All(h => h.InContents && h.Preview?.Contains("lantern") == true),
                "matching name and body share one row, names retain their position");
            var again = await cache.FindAsync(opted, query, 100, false, default);
            expect(again.Matches.Hits.All(h => !h.InContents && h.Preview == null),
                "snippets do not enter the persistent filename snapshot");
            var textOnly = await cache.FindAsync(opted, query, 100, false, default, includeNames: false);
            expect(textOnly.Matches.Hits.Count == 0 && textOnly.GenerationId == page.GenerationId,
                "contents-only mode reuses the same metadata");
            foreach (string shortText in new[] { "", "ab", "ext:txt", "-private", "in:Docs" })
                expect((await cache.FindContentsAsync(page, opted, shortText, 100, default)).Inspected == 0,
                    "short terms and filters alone do not start reads");
            File.WriteAllText(second, "Changed data");
            var stale = await cache.FindContentsAsync(page, opted, query, 100, default);
            expect(stale.Total == 1 && stale.Skipped == 1, "a changed file never supplies a stale excerpt");
            var blocked = await cache.FindAsync(names, query, 100, false, default);
            expect(blocked.GenerationId != page.GenerationId, "revoking content access retires the old generation");
            bool cancelled = false;
            try { await cache.FindContentsAsync(page, opted, query, 100, default); }
            catch (OperationCanceledException) { cancelled = true; }
            expect(cancelled, "a prior-generation content request cannot read after opt-out");
            expect((await cache.FindContentsAsync(blocked, names, query, 100, default)).Inspected == 0,
                "no read after opt-out");
            cache.Clear();
        }
        finally
        {
            foreach (string file in new[] { first, second, third, fourth }) File.Delete(file);
            Directory.Delete(old);
            Directory.Delete(docs);
            Directory.Delete(root);
        }
    }
}
