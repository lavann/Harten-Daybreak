using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

internal static class FileSearchChecks
{
    internal static async Task Run(string folder, Action<bool, string> expect)
    {
        string sandbox = Directory.CreateDirectory(Path.Combine(folder, "search-" + Guid.NewGuid().ToString("N"))).FullName;
        try { await Exercise(sandbox, expect); }
        finally
        {
            string documents = Path.Combine(sandbox, "Documents test");
            string year = Path.Combine(documents, "2019"), other = Path.Combine(sandbox, "Other");
            File.Delete(Path.Combine(documents, "Design Overview.txt"));
            File.Delete(Path.Combine(documents, "Moved.txt"));
            File.Delete(Path.Combine(year, "Design Options.pdf"));
            File.Delete(Path.Combine(other, "Code.exe"));
            foreach (string directory in new[] { year, documents, other, sandbox })
                if (Directory.Exists(directory)) Directory.Delete(directory);
        }
    }

    private static async Task Exercise(string folder, Action<bool, string> expect)
    {
        string root = Directory.CreateDirectory(Path.Combine(folder, "Documents test")).FullName;
        string child = Directory.CreateDirectory(Path.Combine(root, "2019")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(folder, "Other")).FullName;
        string first = Path.Combine(root, "Design Overview.txt");
        File.WriteAllText(first, "test");
        File.WriteAllText(Path.Combine(child, "Design Options.pdf"), "test");
        File.WriteAllText(Path.Combine(other, "Code.exe"), "not executable");
        var scope = new SearchFolders { Roots = [root] };
        using var cache = new FileSearchCache();
        Task<FilePage> Find(string query, bool force = false) =>
            cache.FindAsync(scope, query, 12, force, CancellationToken.None);
        var page = await Find("Design");
        expect(page.Count == 2 && page.Matches.Total == 2 && page.Skipped == 0, "one scoped inventory for nested files");
        var one = page.Matches.Hits.Single(h => h.File.FullPath == first);
        var next = await Find("overview");
        expect(ReferenceEquals(one.File, next.Matches.Hits.Single().File), "successive queries reuse the prepared inventory");
        expect(FileResults.CanOpen(one.File), "ordinary text documents open on explicit request");
        foreach (string type in new[] { ".EXE", ".bat", ".cmd", ".lnk", ".ps1", ".url", ".scr", ".js", ".reg", ".vbs", ".docm", ".html", ".svg" })
            expect(!FileResults.CanOpen(one.File with { FullPath = first + type }), "programs and active content are reveal-only");
        expect(!FileResults.CanOpen(one.File with { FullPath = first + "\u202E.txt" }), "deceptive direction controls are reveal-only");
        StartEntry[] standard = [new("app:demo", "Design", "", "Apps", ""), new("app:tool", "Design tools", "", "Apps", "")];
        expect(FileResults.Merge(standard, page.Matches, "Design", "All")[0] == standard[0],
            "exact launcher selection stays first");
        expect(FileResults.Merge(standard, next.Matches, "Design Overview.txt", "All")[0].File?.File == one.File,
            "exact file precedes incomplete app match");
        expect(FileResults.Merge(standard, page.Matches, "", "All").Length == 2 &&
            FileResults.Merge(standard, page.Matches, "design", "Apps").Length == 2 &&
            FileResults.Merge(standard, page.Matches, "design", "Files").All(r => r.File != null),
            "file results never leak into unqueried All, Apps, or history");
        expect(StartIndex.Find(standard, new StartLibrary(), "desgin", "Apps").First().Name == "Design",
            "app search can recover a transposition");
        scope = scope.Select(child, false);
        var limited = await Find("design");
        expect(limited.Count == 1 && limited.Excluded >= 1 && limited.Matches.Hits.Single().File.FullPath == first,
            "changing only exclusions invalidates the index");
        File.Move(first, Path.Combine(root, "Moved.txt"));
        expect(!FileInventory.IsCurrent(one.File, scope.Roots, scope.Excluded), "renamed result cannot be activated");
        var moved = await Find("moved", true);
        expect(moved.Count == 1 && moved.Matches.Total == 1, "F5 picks up renamed files");
        scope = new SearchFolders { Roots = [other] };
        var changed = await Find("Code");
        expect(changed.Count == 1 && !FileResults.CanOpen(changed.Matches.Hits.Single().File), "changing roots drops old results");
        expect((await Find("Design")).Matches.Total == 0, "old roots never reappear");
        bool cancelled = false;
        try { await cache.FindAsync(scope, "query", 8, false, new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled = true; }
        expect(cancelled, "cancelled requests do not return stale selections");
        cache.TrimIdle(Environment.TickCount64 + 301000);
        var renewed = await Find("Code");
        expect(!ReferenceEquals(renewed.Matches.Hits.Single().File, changed.Matches.Hits.Single().File),
            "idle expiry releases the matching index and builds a fresh one on demand");
        cache.Clear();
        expect(!cache.NeedsRefresh, "clearing the inventory drops pending refreshes");
        expect(!StartIndex.Core(new Profile { PulsePrivate = true }, new PulseSnapshot([], DateTimeOffset.Now, null),
            new StartLibrary()).Any(e => e.Key == "cmd:files"), "private mode omits the file search command");
    }
}
