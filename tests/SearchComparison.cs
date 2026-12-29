using System;
using System.Diagnostics;
using System.Linq;

namespace Daybreak;

// --compare-search: same synthetic names and hit oracle as winrust-benchmark.rs.
// Timing includes parsing, matching, ranking and materialising the first 100
// results. Enumeration, content reads and app/UI startup are outside the timer.
internal static class SearchComparison
{
    private const int Limit = 100, Warmups = 5, Samples = 21;
    private sealed record Case(string Label, string Query, Func<int, bool> Includes);
    private static readonly Case[] Queries =
    [
        new("budget", "\"budget\"", i => i % 8 is 0 or 5),
        new("report annual", "\"report\" \"annual\"", i => i % 8 == 7),
        new("checklist", "\"checklist\"", i => i % 8 == 2),
        new("98765", "\"98765\"", i => i == 98_765),
        new("quartz", "\"quartz\"", _ => false),
        new("*.pdf", "ext:pdf", i => i % 5 == 0),
        // Recall checks. WinRust's literal matcher is expected to find zero.
        new("budegt", "budegt", i => i % 8 is 0 or 5),
        new("bdgt", "bdgt", i => i % 8 is 0 or 5),
        new("apr", "apr", i => i % 8 == 7)
    ];

    internal static SearchFile[] Fixture()
    {
        const string root = @"C:\Example\Documents";
        string[] names = ["Budget report", "Annual summary", "ReleaseChecklist", "ProjectPlan",
            "Quarterly accounts", "Budget draft", "Weekly report", "Annual Progress Report"];
        string[] extensions = ["pdf", "xlsx", "md", "txt", "docx"];
        return Enumerable.Range(0, 100_000).Select(i =>
            new SearchFile(root, FormattableString.Invariant($@"{root}\Team {i % 37}\{names[i % names.Length]} {i}.{extensions[i % extensions.Length]}"),
                DateTimeOffset.UnixEpoch.AddMinutes(i), 1000 + i)).ToArray();
    }

    internal static void Run()
    {
        var files = Fixture();
        var standard = Measure(files, native: false, reference: null);
        Measure(files, native: true, reference: standard);
    }

    private static FileHit[][] Measure(SearchFile[] files, bool native, FileHit[][]? reference)
    {
        long before = GC.GetTotalMemory(true);
        long start = Stopwatch.GetTimestamp();
        var index = new FileMatcher(files, default, native: native);
        double build = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long growth = GC.GetTotalMemory(true) - before;
        string requested = native ? "Rust" : "Standard";
        Console.WriteLine(FormattableString.Invariant(
            $"Daybreak | requested={requested} | files={files.Length} | build_ms={build:F3} | extra_managed_MiB={growth / 1048576d:F2}"));
        Console.WriteLine("query,hits,id_sum,returned,median_ms,p95_ms,engine");
        var top = new FileHit[Queries.Length][];
        for (int k = 0; k < Queries.Length; k++)
        {
            var test = Queries[k];
            var all = index.Find(test.Query, files.Length, default);
            if (native && NativeFileSearch.Required && all.Engine!="Rust")
                throw new InvalidOperationException("A required native query used the fallback engine.");
            if (all.Error != null || all.Hits.Count != all.Total) throw new InvalidOperationException($"Incomplete result for {test.Label}.");
            var ids = all.Hits.Select(hit =>
            {
                int i = checked((int)hit.File.Size - 1000);
                if ((uint)i >= files.Length || hit.File != files[i]) throw new InvalidOperationException("Unexpected fixture identity.");
                return i;
            }).Order().ToArray();
            if (!ids.SequenceEqual(Enumerable.Range(0, files.Length).Where(test.Includes)))
                throw new InvalidOperationException($"Incorrect full match set for {test.Label}.");
            top[k] = all.Hits.Take(Limit).ToArray();
            if (reference != null && !top[k].SequenceEqual(reference[k]))
                throw new InvalidOperationException($"Ranking differs from Standard for {test.Label}.");

            string? engine = null;
            var times = new double[Samples];
            for (int n = 0; n < Warmups + Samples; n++)
            {
                start = Stopwatch.GetTimestamp();
                var page = index.Find(test.Query, Limit, default);
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (n >= Warmups) times[n - Warmups] = ms;
                engine ??= page.Engine;
                if (page.Engine != engine || page.Error != null || page.Total != ids.Length || !page.Hits.SequenceEqual(top[k]))
                    throw new InvalidOperationException($"Unstable engine or ranking for {test.Label}.");
            }
            Array.Sort(times);
            // Nearest-rank p95 of 21 samples is the twentieth value.
            Console.WriteLine(FormattableString.Invariant(
                $"{test.Label},{ids.Length},{ids.Sum(i => (long)i)},{top[k].Length},{times[10]:F3},{times[19]:F3},{engine}"));
        }
        GC.KeepAlive(index);
        return top;
    }
}
