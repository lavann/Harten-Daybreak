using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

// Synthetic paths only. No file opens or filesystem enumeration.
internal static class FileMatcherChecks
{
    private const string Root = @"C:\Fictional\Library";
    private static readonly DateTimeOffset Now = new(2030, 2, 1, 12, 0, 0, TimeSpan.Zero);
    private static SearchFile File(string relative, int age = 0) =>
        new(Root, Root + "\\" + relative, Now.AddMinutes(-age), 512);

    internal static void Run(Action<bool, string> expect)
    {
        SearchFile[] inputs =
        [
            File(@"Finance\Budget.pdf", 20), File(@"Plans\Budget.xlsx", 5), File(@"Drafts\Budget proposal.pdf"),
            File(@"Finance\Annual budget.pdf"), File(@"Finance\Overbudget.docx"), File(@"Budget\Notes.md"),
            File(@"Quarterly reports\Revenue report.pdf"), File(@"Archive\Revenue report.pdf", 2),
            File(@"Quarterly reports\Revenue final report.pdf"), File(@"Quarterly reports\Report revenue.csv"),
            File(@"Source\HTTPServerConfig.cs"), File(@"Source\FileMatcher.cs"), File(@"Source\User-Account-Panel.tsx"),
            File(@"Photos\Café au lait.jpg"), File(@"Release\site.tar.gz"), File(@"Source\cost[1].txt"),
            File(@"Plans\Budget.pdf.bak"), File(@"Source\ReadMe"), File(@"Source\Résumé.md")
        ];
        var index = new FileMatcher(inputs, default);
        FileMatches Find(string query, int limit = 50) => index.Find(query, limit, default);
        SearchFile[] Files(string query) => Find(query).Hits.Select(hit => hit.File).ToArray();
        expect(Files("budget.pdf")[0] == inputs[0], "exact filename outranks a newer longer name");
        var budget = Files("budget");
        expect(budget.Take(2).SequenceEqual([inputs[1], inputs[0]]), "recency breaks ties between exact stems");
        expect(Array.IndexOf(budget, inputs[2]) < Array.IndexOf(budget, inputs[3]) &&
            Array.IndexOf(budget, inputs[3]) < Array.IndexOf(budget, inputs[4]) &&
            Array.IndexOf(budget, inputs[4]) < Array.IndexOf(budget, inputs[5]),
            "prefix, word, infix and directory rank in order");
        expect(Files("HSC").Single() == inputs[10] && Files("uap").Single() == inputs[12],
            "recognize upper-case runs, camel case and punctuation boundaries");
        expect(Files("fm")[0] == inputs[11], "two consecutive visible initials are searchable");
        expect(Files("FileMatcehr")[0] == inputs[11], "transposed letters across the full stem");
        expect(Files("budegt")[0] == inputs[1] && Files("budgget")[0] == inputs[1] &&
            Files("budet")[0] == inputs[1], "adjacent transposition, extra character and dropped letter");
        expect(Files("bdgt")[0].Name.StartsWith("Budget", StringComparison.Ordinal), "tight ordered subsequence");
        expect(Files("  RePoRt\tREVENUE  ").First() == inputs[9], "phrase ranking within unordered case-insensitive terms");
        expect(Files("revenue report").Contains(inputs[9]), "reversed terms still match");
        expect(Files("quarterly revenue ext:csv").Single() == inputs[9], "combine ancestor and filename terms");
        expect(Files("source/filematcher.cs").Single() == inputs[11] &&
            Files(@"SOURCE\HTTPServerConfig.cs").Single() == inputs[10], "both directory separators work");
        expect(Files("Fictional").Length == 0, "implicit folder search excludes parent directories above the chosen root");
        expect(Files("\"Revenue report\"").SequenceEqual([inputs[6], inputs[7]]), "quoted phrase requires adjacency");
        expect(Files("\"budegt\"").Length == 0 && Files("\"bdgt\"").Length == 0, "quoted matches disable fuzzy spelling");
        expect(Files("cost[1]").Single() == inputs[15] && Files(".*").Length == 0, "patterns are plain text");
        expect(Files("CAFÉ").Single() == inputs[13] && Files("résumé").Single() == inputs[18],
            "use invariant case folding for Unicode names");
        expect(Files("readme").Single() == inputs[17], "extensionless names are searchable");
        expect(Files("budget EXT:.PDF -drafts").SequenceEqual([inputs[0], inputs[3]]),
            "extension is exact and an exclusion can match a folder");
        expect(Files("ext:tar.gz").Single() == inputs[14] && Files("ext:pdf").All(f => !f.Name.EndsWith(".bak")),
            "compound extensions and final suffixes");
        expect(Files("in:\"quarterly reports\" -final ext:pdf").Single() == inputs[6],
            "combine quoted folder, exclusion and extension");
        expect(Files("\"Revenue report\" -in:archive").Single() == inputs[6] &&
            Files("revenue -ext:pdf").Single() == inputs[9], "negated filters");
        expect(Files("revenue -\"final report\"").Length == 3 &&
            Files("budget -budegt").Length == budget.Length, "negative terms are literal");
        expect(Files("in:Budget").Single() == inputs[5], "in filter never matches the filename itself");
        expect(Files("-ext:pdf").All(f => !f.Name.EndsWith(".pdf")), "exclusion-only search");
        expect(Find("budget", 2) is { Hits.Count: 2 } clipped && clipped.Total == budget.Length &&
            clipped.Hits.Select(h => h.File).SequenceEqual(budget.Take(2)), "limit keeps true total and the best results");
        expect(Find("budget", 0) is { Hits.Count: 0 } count && count.Total == budget.Length, "zero limit counts only");
        expect(Find("  ").Hits.SequenceEqual(Find("").Hits) && Find("").Hits.First().File.Modified == Now,
            "empty query is recent-first");
        expect(new FileMatcher([], default).Find("", 5, default) is { Total: 0, Hits.Count: 0, Error: null },
            "empty inventory");
        expect(Find("budget").Hits.All(h => h.Score > 0 && !string.IsNullOrWhiteSpace(h.Reason)) &&
            ReferenceEquals(Find("budget.pdf").Hits[0].File, inputs[0]), "return original identity, reason and positive score");
        var reversed = new FileMatcher(inputs.Reverse().ToArray(), default);
        expect(reversed.Find("", 100, default).Hits.SequenceEqual(Find("").Hits),
            "identical scores and dates have stable path ordering");

        foreach (string query in new[] { "\"unfinished", "\"\"", "ext:", "in:", "ext:.", "ext:*.pdf",
            "in:\"\"", "x\"y", new string('x', 513), string.Concat(Enumerable.Repeat("q ", 33)) })
            expect(Find(query) is { Error.Length: > 0, Total: 0, Hits.Count: 0 }, "invalid search is explicit and non-destructive");
        expect(FileMatcher.NameScore("Visual Studio Code", "vsc") > 0 &&
            FileMatcher.NameScore("Microsoft Edge", "edeg") > 0, "application initials and transpositions");
        expect(FileMatcher.NameScore("PowerShell", "shl") > 0 && FileMatcher.NameScore("Powershell", "shl") == 0,
            "a short subsequence needs a real word boundary, including a camel-case transition");
        expect(FileMatcher.NameScore("Application", "application") > FileMatcher.NameScore("Application Files", "application"),
            "exact app name outranks a prefix");
        expect(FileMatcher.NameScore("Calendar", "cr") == 0 && FileMatcher.NameScore("Calendar", "a") == 0 &&
            FileMatcher.NameScore("a0123456789b0123456789c", "abc") == 0,
            "short or scattered partial letters do not generate arbitrary results");
        expect(FileMatcher.NameScore("Configuration", "conifguartion") > 0 &&
            FileMatcher.NameScore("Budget", "budxez") == 0, "two edits require a longer term");
        expect(FileMatcher.NameScore("Build report", "report build") > 0 &&
            FileMatcher.NameScore("Tool", "ext:exe") == 0, "application scoring keeps all words and ignores file filters");

        var cancelled = new CancellationToken(true);
        bool stopped = false;
        try { _ = new FileMatcher(inputs, cancelled); }
        catch (OperationCanceledException) { stopped = true; }
        expect(stopped, "cancelled indexing stops immediately");
        stopped = false;
        try { index.Find("budget", 2, cancelled); }
        catch (OperationCanceledException) { stopped = true; }
        expect(stopped, "cancelled query returns no partial page");
        var expected = Find("budget").Hits;
        var concurrent = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
            i % 2 == 0 ? Find("budget").Hits.SequenceEqual(expected) : Files("HSC").Single() == inputs[10])).ToArray();
        expect(Task.WhenAll(concurrent).GetAwaiter().GetResult().All(x => x), "independent queries safely share one index");
    }
}
