using System;
using System.Diagnostics;
using System.IO;

namespace Daybreak;

// Optional only. The measured interval includes the verified Windows file reads,
// decoding, matching and snippet creation. No personal search folders are used.
internal static class ContentBenchmark
{
    internal static void Run(string folder)
    {
        var root = Directory.CreateDirectory(Path.Combine(folder, "fixture-" + Guid.NewGuid().ToString("N"))).FullName;
        var selected = Directory.CreateDirectory(Path.Combine(root, "Selected")).FullName;
        const int count = 256;
        string value = new string('a', 16360) + "\nA short project report.";
        try
        {
            for (int i = 0; i < count; i++)
                File.WriteAllText(Path.Combine(i < 64 ? selected : root, $"Notes-{i}.txt"), value);
            var names = new SearchFolders { Roots = [root] };
            using var cache = new FileSearchCache();
            foreach (var scope in new[] { names, names.SelectContent(selected, true), names.SelectContent(root, true) })
            {
                var page = cache.FindAsync(scope, "project", 100, true, default).GetAwaiter().GetResult();
                var sample = cache.FindContentsAsync(page, scope, "project", 100, default).GetAwaiter().GetResult();
                var times = new double[5];
                for (int i = 0; i < times.Length; i++)
                {
                    var clock = Stopwatch.StartNew();
                    sample = cache.FindContentsAsync(page, scope, "project", 100, default).GetAwaiter().GetResult();
                    times[i] = clock.Elapsed.TotalMilliseconds;
                }
                Array.Sort(times);
                Console.WriteLine($"{sample.Inspected}/{count} text files read · {sample.Total} hits · median {times[2]:F1} ms · limited {sample.Truncated}");
            }
        }
        finally
        {
            for (int i = 0; i < count; i++)
                File.Delete(Path.Combine(i < 64 ? selected : root, $"Notes-{i}.txt"));
            Directory.Delete(selected);
            Directory.Delete(root);
        }
    }
}
