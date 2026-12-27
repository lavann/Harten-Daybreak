using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Daybreak;

// Synthetic names only. Separate matching time from folder enumeration and UI debounce.
internal static class FileSearchBenchmark
{
    internal static void Run()
    {
        const string root = @"C:\Example\Documents";
        string[] names = ["Budget report", "Annual summary", "ReleaseChecklist", "ProjectPlan",
            "Quarterly accounts", "Budget draft", "Weekly report", "Annual Progress Report"];
        string[] extensions = ["pdf", "xlsx", "md", "txt", "docx"];
        var files = Enumerable.Range(0, 100_000).Select(i =>
            new SearchFile(root, $@"{root}\Team {i % 37}\{names[i % names.Length]} {i}.{extensions[i % extensions.Length]}",
                DateTimeOffset.UnixEpoch.AddMinutes(i), 1000 + i)).ToArray();
        long before = GC.GetTotalMemory(true);
        var watch = Stopwatch.StartNew();
        var index = new FileMatcher(files, default);
        watch.Stop();
        long extra = GC.GetTotalMemory(true) - before;
        Console.WriteLine($"{files.Length:N0} synthetic paths · build {watch.Elapsed.TotalMilliseconds:F1} ms · additional index memory {extra / 1048576d:F1} MiB");
        foreach (string query in new[] { "budget", "budegt", "apr", "bdgt", "report annual", "in:\"Team 7\" ext:pdf", "report -draft" })
        {
            int matches = index.Find(query, 50, default).Total;
            var elapsed = new double[9];
            for (int i = 0; i < elapsed.Length; i++)
            {
                watch.Restart();
                var result = index.Find(query, 50, default);
                watch.Stop();
                elapsed[i] = watch.Elapsed.TotalMilliseconds;
                if (result.Total != matches || result.Error != null) throw new InvalidOperationException("Inconsistent results");
            }
            Array.Sort(elapsed);
            Console.WriteLine($"{query,-24} {matches,6:N0} results · top 50 median {elapsed[4]:F1} ms");
        }
        GC.KeepAlive(files);
        GC.KeepAlive(index);
        RefreshBenchmark().GetAwaiter().GetResult();
    }

    private static async Task RefreshBenchmark()
    {
        string root = Directory.CreateTempSubdirectory("DaybreakIndex-").FullName;
        var scope = new SearchFolders { Roots = [root] };
        string[] files = Enumerable.Range(0, 2500).Select(i => Path.Combine(root, $"Studio draft {i:0000}.txt")).ToArray();
        try
        {
            foreach (var path in files) File.WriteAllText(path,"Sample");
            using var cache = new FileSearchCache();
            var cold = new double[5];
            var patch = new double[5];
            for (int i = 0; i < cold.Length; i++)
            {
                var baseline = await cache.FindAsync(scope, "draft", 10, true, default);
                cold[i] = cache.Stats.Milliseconds;
                File.AppendAllText(files[i], " edited");
                await FileSearchChecks.WaitForChange(cache);
                var changed = await cache.FindAsync(scope, "draft", 10, false, default);
                if (!cache.Stats.Incremental || baseline.Count != files.Length || changed.Count != files.Length ||
                    changed.Matches.Total != baseline.Matches.Total) throw new InvalidOperationException("Bad refresh.");
                patch[i] = cache.Stats.Milliseconds;
            }
            Console.WriteLine($"{files.Length:N0} local files · fresh index {cold.Order().ElementAt(2):F2} ms · one edit {patch.Order().ElementAt(2):F2} ms · median of five builds excluding debounce and matching");
        }
        finally
        {
            foreach (var path in files) File.Delete(path);
            Directory.Delete(root);
        }
    }
}
