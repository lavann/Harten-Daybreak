using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Daybreak;

// Same in-memory fixture as the WinRust comparison. Run separately from
// the test suite so the first preparation includes cold matcher code.
internal static class IndexBenchmark
{
    internal static void Run()
    {
        if (NativeFileSearch.Available == null) throw new InvalidOperationException("Native matcher required.");
        var files = SearchComparison.Fixture();
        var start = Stopwatch.GetTimestamp();
        var index = new FileMatcher(files, default);
        double cold = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (index.Find("budget",1,default).Engine != "Rust") throw new InvalidOperationException();
        Console.WriteLine(FormattableString.Invariant($"First build {cold:F3} ms (DLL loaded)"));
        var old = files[1000];
        var renamed = old with { FullPath = old.FullPath + ".renamed" };
        var rename = new Dictionary<string, SearchFile?>(StringComparer.OrdinalIgnoreCase)
            { [old.FullPath] = null, [renamed.FullPath] = renamed };
        var edit = new Dictionary<string, SearchFile?>(StringComparer.OrdinalIgnoreCase)
            { [old.FullPath] = old with { Size = old.Size + 1 } };
        Measure("build", () => new FileMatcher(files, default));
        Measure("rename", () => index.Patch(rename,default)!);
        Measure("metadata", () => index.Patch(edit,default)!);
        if (index.Patch(rename,default)!.Find("ext:renamed",1,default).Hits.Single().File != renamed ||
            index.Find("ext:renamed",1,default).Total != 0) throw new InvalidOperationException("Snapshot mismatch.");
        long before = GC.GetTotalMemory(true);
        _ = index.Find("café",1,default);
        long after = GC.GetTotalMemory(true);
        Console.WriteLine(FormattableString.Invariant($"Unicode retained delta {(after-before)/1048576d:F2} MiB after full collection"));
        GC.KeepAlive(index);
        GC.KeepAlive(files);
    }

    private static void Measure(string label, Func<FileMatcher> operation)
    {
        var elapsed = new double[15];
        var allocated = new long[15];
        for (int i=-3; i<elapsed.Length; i++)
        {
            long before = GC.GetTotalAllocatedBytes(true);
            long start = Stopwatch.GetTimestamp();
            var result = operation();
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long bytes = GC.GetTotalAllocatedBytes(true)-before;
            if (result.Count != 100_000) throw new InvalidOperationException("Incomplete fixture.");
            if (i>=0) { elapsed[i]=ms; allocated[i]=bytes; }
            GC.KeepAlive(result);
        }
        Console.WriteLine(FormattableString.Invariant($"{label} median {elapsed.Order().ElementAt(7):F3} ms allocated {allocated.Order().ElementAt(7)/1048576d:F3} MiB"));
    }
}
