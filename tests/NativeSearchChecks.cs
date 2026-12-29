using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

// Synthetic metadata only. Use the ordinary matcher as an independent oracle,
// including hit reason, rank, identity, parser errors, and count beyond the page.
internal static class NativeSearchChecks
{
    private const string Root = @"C:\Fictional\Studio";
    private static SearchFile File(string suffix, int id) =>
        new(Root, Root + "\\" + suffix, DateTimeOffset.UnixEpoch.AddMinutes(id % 7).ToOffset(
            TimeSpan.FromHours(id % 5 - 2)), id);

    private static bool Same(FileMatches a, FileMatches b) =>
        a.Total == b.Total && a.Error == b.Error && a.Hits.SequenceEqual(b.Hits) &&
        a.Hits.Zip(b.Hits).All(h => ReferenceEquals(h.First.File, h.Second.File));

    private static FileMatches Check(Action<bool, string> expect, FileMatcher reference, FileMatcher candidate,
        string query, int limit = 40)
    {
        var expected = reference.Find(query, limit, default);
        var actual = candidate.Find(query, limit, default);
        expect(Same(expected, actual), $"query parity for '{query}' with limit {limit} using {actual.Engine}");
        return actual;
    }

    internal static void Run(Action<bool, string> expect)
    {
        var rng = new Random(0x3_02);
        string[] words = ["A", "API", "HTTPServer", "XMLReader", "v2Beta", "Invoice", "Budget", "Accounts",
            "Ship", "Checksum", "Library", "Report", "Annual", "Paper", "Final", "Progress", "Draft", "Roadmap"];
        string[] gaps = ["", "-", "_", " ", "..", "+", "[1]", "00"];
        string[] extensions = [".txt", ".PDF", ".tar.gz", ".docx", ".v2.json", ".c++", ""];
        string Pick(string[] values) => values[rng.Next(values.Length)];
        string Part() => rng.Next(3) switch
        {
            0 => Pick(words).ToUpperInvariant(), 1 => Pick(words).ToLowerInvariant(), _ => Pick(words)
        };
        var files = Enumerable.Range(0, 384).Select(i => File(
            $@"Team {i % 9}\{Part()}\{Part()}{Pick(gaps)}{Part()}{Pick(gaps)}{Part()}{Pick(extensions)}", i)).ToList();
        files.AddRange([
            File(@"Team 2\HTTPServerConfig.cs", 400), File(@"Team 2\XMLReader-v2Beta.cs", 401),
            File(@"Team 2\cost[1]+tax(2026).csv", 402), File(@"Design\Annual Progress Report.pdf", 403),
            File(@"Media\Budget.txt", 404), File(@"Media\budget.txt", 411),
            File(@"Media\Budget.txt", 418), File(@"Media\Budget.txt", 418),
            File(@"Media\-Final", 419), File(@"Media\[" + new string('q', 251) + "].x", 420)
        ]);
        var standard = new FileMatcher(files, default, native: false);
        var native = new FileMatcher(files, default, native: true);
        var first = Check(expect, standard, native, "budget");
        if (NativeFileSearch.Required || NativeFileSearch.Available != null)
            expect(first.Engine == "Rust", "the packaged ASCII query must use the native engine");
        else
            expect(first.Engine == "Standard", "a build without the native library uses the managed engine");
        foreach (string query in new[]
        {
            "", " ", "b", "bUdgET.TxT", "budegt", "bdgt", "accoutns", "HSC", "XR", "v2b", "APR",
            "annual report", "progress annual report", "studio", "fictional", @"Team 2\XMLReader", "Media/budget",
            "cost[1]+tax(2026)", "\"-Final\"", "ext:PDF", "ext:tar.gz", "EXT:.C++", "report -in:Design",
            "in:\"Team 2\" -ext:json", "\"Annual Progress\" -draft", "-in:Media -ext:c++", "-\"Team 8\"",
            "ext:.", "ext:*.doc", "in:", "\"invalid", string.Join(" ", Enumerable.Repeat("A", 32)),
            string.Join(" ", Enumerable.Repeat("B", 33)), new string('q', 251), new string('x', 512),
            new string('x', 513)
        }) Check(expect, standard, native, query, files.Count);

        for (int n = 0; n < 96; n++)
        {
            var text = Part();
            string term = (n % 6) switch
            {
                0 => text + " " + Part(),
                1 => text + " -ext:pdf -in:\"Team " + rng.Next(9) + "\"",
                2 => text.Length < 4 ? text : text[0..1] + text[2] + text[1] + text[3..],
                3 => "\"" + text + Pick(gaps) + Part() + "\"",
                4 => new string(text.Where((_, i) => i % 2 == 0).ToArray()),
                _ => $"in:\"Team {rng.Next(9)}\" -{text}"
            };
            Check(expect, standard, native, term, rng.Next(-1, 18));
        }

        var duplicate = new Dictionary<string, SearchFile?>(StringComparer.OrdinalIgnoreCase)
            { [Root + @"\Media\Budget.txt"] = null };
        expect(standard.Patch(duplicate, default) == null && native.Patch(duplicate, default) == null,
            "ambiguous case variants require a fresh scan");
        CheckPatches(expect);
        CheckParallel(expect);
        CheckCompactBlocks(expect);
    }

    private static void CheckCompactBlocks(Action<bool,string> expect)
    {
        var rows = Enumerable.Range(0, 4096).Select(i => File($@"Team\Budget{i}.pdf",i)).ToArray();
        rows[4] = rows[4] with { Root = Root + @"\Team" };
        // Fill an entire block with Unicode rows, then mix Unicode and ASCII
        // in the next one. Verify scoped terms across a shared folder boundary.
        for (int i=1024; i<=2048; i++) rows[i] = File($@"Été\Plan{i}.txt",i);
        rows[4095] = File(@"Team\" + string.Concat(Enumerable.Repeat("a1",127)) + "b",4095);
        var standard = new FileMatcher(rows,default,native:false);
        var compact = new FileMatcher(rows,default);
        foreach (var query in new[] { @"Team\Budget4", @"Studio\Team\Budget", @"-Team\Budget4",
            @"-Studio\Team\Budget", @"in:Studio\Team", "Été", "plan1024", "a1b", "in:Team -ext:pdf", "" })
            Check(expect,standard,compact,query,rows.Length);
        var edit = new Dictionary<string,SearchFile?>(StringComparer.OrdinalIgnoreCase)
            { [rows[0].FullPath] = rows[0] with { Size = 10_000 } };
        var newer = compact.Patch(edit,default)!;
        var latest = newer.Find("Budget0.pdf",1,default);
        expect(latest.Hits[0].File.Size == 10_000 && compact.Find("Budget0.pdf",1,default).Hits[0].File == rows[0],
            "old readers see the original metadata while a new reader gets the edit");
        var added = File(@"Team\Renamed.pdf",5000);
        var rename = new Dictionary<string,SearchFile?>(StringComparer.OrdinalIgnoreCase)
            { [rows[3080].FullPath] = null, [added.FullPath] = added };
        var renamed = newer.Patch(rename,default)!;
        var reference = standard.Patch(edit,default)!.Patch(rename,default)!;
        Check(expect,reference,renamed,"ext:pdf",rows.Length);
        Check(expect,reference,renamed,"Été");
        if (NativeFileSearch.Available != null)
        {
            expect(compact.PackedBytes > 0 && compact.PackedBytes < rows.Length * 64L,
                "packed names count only the native rows and used payload");
            expect(compact.SharedBlocks(newer) == 4 && newer.SharedBlocks(renamed) == 3,
                "ASCII metadata shares every block and a local rename keeps unrelated blocks");
        }
        var cancelled = false;
        try { compact.Patch(rename, new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled = true; }
        expect(cancelled, "cancellation prevents publishing partially rebuilt blocks");
    }

    private static void CheckPatches(Action<bool, string> expect)
    {
        var keep = File(@"Media\Budget.md", 1);
        var old = File(@"Rédaction\Budget.md", 2);
        var removed = File(@"Unicode\三月☕.txt", 3);
        var added = File(@"Media\BUDGET-2026.md", 4);
        SearchFile[] files = [keep, old, removed, File(@"Art\Résumé.txt", 5), File(@"Media\Café.md", 6)];
        var standard = new FileMatcher(files, default, native: false);
        var native = new FileMatcher(files, default, native: true);
        var mixed = Check(expect, standard, native, "budget");
        if (NativeFileSearch.Available != null)
            expect(mixed.Engine == "Rust + Unicode", "ASCII queries merge native and fallback rows");
        foreach (string q in new[] { "CAFÉ", "résumé", "in:Rédaction", "三月", "☕", "budget -in:Rédaction" })
            expect(Check(expect, standard, native, q).Engine == "Standard", "Unicode query keeps invariant matching");

        var changed = old with { Modified = old.Modified.AddDays(1), Size = 9000 };
        var edits = new Dictionary<string, SearchFile?>(StringComparer.OrdinalIgnoreCase) { [old.FullPath] = changed };
        var a = standard.Patch(edits, default)!;
        var b = native.Patch(edits, default)!;
        var fresh = Check(expect, a, b, "budget", 1);
        expect(fresh.Hits[0].File == changed && mixed.Hits[0].File == old &&
            Same(mixed, native.Find("budget", 40, default)), "metadata patches preserve old readers and use the new identity");
        edits.Clear();
        edits[removed.FullPath] = null;
        edits[keep.FullPath] = null;
        edits[added.FullPath] = added;
        var nextA = a.Patch(edits, default)!;
        var nextB = b.Patch(edits, default)!;
        expect(nextB.Count == files.Length - 1 && Check(expect, nextA, nextB, "三月").Total == 0 &&
            Check(expect, nextA, nextB, "budget").Hits.Any(h => h.File == added),
            "deletions and additions update the same snapshot");
        Check(expect, nextA, nextB, "");
        Check(expect, nextA, nextB, "ext:md", 0);
        expect(nextB.Patch(edits, default) == null, "unknown deletion is not applied twice");
    }

    private static void CheckParallel(Action<bool, string> expect)
    {
        // Uneven batch and partition boundaries. Equal timestamps deliberately
        // force path and index tie-breaking across worker queues.
        var rows = Enumerable.Range(0, 32_781).Select(i =>
            File($@"Set {i % 19}\BudgetReport-{i:D6}.txt", i)).ToArray();
        var standard = new FileMatcher(rows, default, native: false);
        var native = new FileMatcher(rows, default, native: true);
        var page = Check(expect, standard, native, "budget", 100);
        var other = Check(expect, standard, native, "in:\"Set 8\" ext:txt", 17);
        expect(page.Total == rows.Length && page.Hits.Count == 100 &&
            Check(expect, standard, native, "budget", 0).Total == rows.Length, "parallel merge retains uncapped totals");
        if (NativeFileSearch.Required) expect(page.Engine == "Rust", "large inventory uses native search");
        var jobs = Enumerable.Range(0, 4).Select(i => Task.Run(() => i % 2 == 0
            ? Same(page, native.Find("budget", 100, default))
            : Same(other, native.Find("in:\"Set 8\" ext:txt", 17, default)))).ToArray();
        expect(Task.WhenAll(jobs).GetAwaiter().GetResult().All(x => x), "concurrent native queries keep separate ranking state");
        bool cancelled = false;
        try { native.Find("budget", 100, new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled = true; }
        expect(cancelled, "cancelled native queries cannot return partial hits");
    }
}
