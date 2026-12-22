using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Daybreak;

internal static class ContentSearchChecks
{
    private const string Root = @"C:\Example\Library";
    private const string Selected = Root + @"\Reference";
    private static readonly SearchFolders Scope = new()
    {
        Roots = [Root], ContentRoots = [Selected], ContentExcluded = [Selected + @"\Private"],
        Excluded = [Selected + @"\Hidden"]
    };

    // These paths are metadata fixtures only. An injected reader supplies all their text.
    private static SearchFile FileRow(string relative, int recent = 0, int size = 64) =>
        new(Root, Selected + "\\" + relative, DateTimeOffset.UnixEpoch.AddSeconds(recent), size)
            { Volume = 1, FileId = Guid.NewGuid() };

    internal static void Run(string folder, Action<bool, string> expect)
    {
        var calls = new List<string>();
        string? Reader(SearchFile file, SearchFolders _, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            calls.Add(file.Name);
            return file.Name switch
            {
                "one.txt" => "Roadmap for ÉTÉ\nAlpha beta at example/path.\nUnrelated line.",
                "two.txt" => "Beta then alpha",
                "three.md" => "Beta" + new string(' ', 180) + "alpha",
                "four.txt" => "alpha beta delayed",
                "draft.txt" => "Alpha beta",
                "five.txt" => "Only alphabetically.",
                _ => throw new InvalidOperationException("Out-of-scope file reached the test reader.")
            };
        }
        SearchFile[] entries =
        [
            FileRow(@"Design docs\one.txt", 1), FileRow(@"Design docs\two.txt", 4),
            FileRow(@"Design docs\three.md", 3), FileRow(@"Design docs\four.txt", 6),
            FileRow(@"Design docs\draft.txt", 5), FileRow("five.txt", 2),
            FileRow(@"Private\excluded.txt"), FileRow(@"Hidden\excluded.txt"),
            FileRow("outside.txt") with { FullPath = Selected + @"-other\outside.txt" },
            FileRow("unselected.txt") with { FullPath = Root + @"\Elsewhere\unselected.txt" },
            FileRow("empty.txt", size: 0), FileRow("large.txt", size: FileText.MaxBytes + 1)
        ];
        ContentMatches Find(string query, int limit = 20) =>
            ContentSearch.FindCore(entries, Scope, query, limit, default, Reader);
        foreach (string query in new[] { "", " ", "a", "it", "it is", "-word", "ext:txt", "in:docs -old",
            "in:reference ab", "abc -ext:", "\"incomplete", "\"a  b\"" })
        {
            expect(!ContentSearch.CanSearch(query) && Find(query) is { Total: 0, Inspected: 0 } && calls.Count == 0,
                "no reads for incomplete, very short or filter-only searches");
        }
        expect(Find("\"incomplete").Error is { Length: > 0 } && Find("ext:bad* term").Error is { Length: > 0 },
            "syntax errors are actionable");
        expect(ContentSearch.FindCore(entries, Scope with { ContentRoots = [] }, "alpha", 10, default, Reader)
            is { Total: 0, Inspected: 0 } && calls.Count == 0, "filename search alone never authorizes text reads");
        expect(ContentSearch.CanSearch("a beta") && ContentSearch.CanSearch("ÉTÉ"), "one qualifying positive term is enough");

        var result = Find("bEtA ALPHA");
        expect(result is { Inspected: 6, Total: 5, Skipped: 0, Truncated: false, Error: null },
            "all literal terms may appear anywhere in either order");
        expect(calls.SequenceEqual(["four.txt", "draft.txt", "two.txt", "three.md", "five.txt", "one.txt"]),
            "newest eligible sources first with both exclusions and directory boundaries enforced");
        expect(Find("\"alpha beta\"").Total == 3 && Find("example/path").Total == 1 &&
            Find("été").Total == 1 && Find("alhpa").Total == 0 && Find("a.*a").Total == 0,
            "phrases, slashes and Unicode stay literal without fuzzy or regex matching");
        expect(Find("one.txt").Total == 0 && Find("alpha -\"beta delayed\"").Total == 5,
            "filename alone cannot create a content hit and a negative phrase applies to the body");
        calls.Clear();
        var filtered = Find("IN:\"design docs\" EXT:.TXT -draft -delayed alpha beta");
        expect(filtered.Total == 2 && calls.SequenceEqual(["four.txt", "two.txt", "one.txt"]),
            "apply extension, folder, and literal path exclusions before reading");
        expect(Find("alpha -ext:txt").Hits is [{ File.Name: "three.md" }] &&
            Find("alpha -in:\"design docs\"").Hits is [{ File.Name: "five.txt" }], "negated filters");
        var best = Find("alpha beta -draft -delayed", 1);
        expect(best is { Total: 3, Hits: [{ File.Name: "one.txt", InContents: true, Preview: "Alpha beta at example/path." }] } &&
            ReferenceEquals(best.Hits[0].File, entries[0]), "a late stronger phrase replaces weaker hits and keeps the exact file");
        expect(Find("alpha", 0) is { Total: 6, Hits.Count: 0 }, "count-only search retains a truthful total");
        var tied = ContentSearch.FindCore([FileRow("z.txt"), FileRow("b.txt"), FileRow("a.txt")], Scope, "alpha", 2,
            default, (_, _, _) => "alpha");
        expect(tied.Hits.Select(x => x.File.Name).SequenceEqual(["a.txt", "b.txt"]), "deterministic ties after recency");

        string? Preview(string content) => ContentSearch.FindCore([entries[0]], Scope, "alpha", 1, default,
            (_, _, _) => content).Hits.Single().Preview;
        expect(Preview("Alpha line\npassword=fictional") == null && Preview("Alpha example@example.invalid") == null &&
            Preview("Alpha " + new string('x', 50)) == null, "omit snippets with sensitive markers or opaque strings");
        string? clipped = Preview(string.Concat(Enumerable.Repeat("Example 🎨 ", 50)) + "Alpha\tend");
        expect(clipped is { Length: <= 162 } && clipped.Contains("Alpha end") && !char.IsLowSurrogate(clipped[0]),
            "show a short, single-line Unicode excerpt around a late match");
        var failed = ContentSearch.FindCore(entries[..3], Scope, "alpha", 3, default, (file, _, _) => file.Name switch
        {
            "two.txt" => throw new IOException(), "three.md" => null, _ => "alpha"
        });
        expect(failed is { Total: 1, Inspected: 1, Skipped: 2 }, "access failures leave other results available");
        CheckBounds(expect);
        CheckLocalFixture(folder, expect);
    }

    private static void CheckBounds(Action<bool, string> expect)
    {
        SearchFile[] files = Enumerable.Range(0, ContentSearch.MaxFiles + 5).Select(i => FileRow($"sample-{i}.txt", i)).ToArray();
        var selected = ContentSearch.FindCore(files, Scope, "sample", 2, default, (_, _, _) => "sample");
        expect(selected.Truncated && selected.Inspected == ContentSearch.MaxFiles &&
            selected.Hits[0].File == files[^1], "select the newest eligible files before enforcing the read limit");
        var large = files[..64].Select(f => f with { Size = FileText.MaxBytes }).ToArray();
        var sourceBound = ContentSearch.FindCore(large, Scope, "sample", 2, default, (_, _, _) => "sample");
        expect(sourceBound.Truncated && sourceBound.Inspected == ContentSearch.MaxSourceBytes / FileText.MaxBytes,
            "enforce the source-byte budget even for short extracted text");
        string expanded = new('x', FileText.MaxChars);
        var textBound = ContentSearch.FindCore(files[..64], Scope, "sample", 1, default, (_, _, _) => expanded);
        expect(textBound.Truncated && textBound.Inspected == ContentSearch.MaxChars / FileText.MaxChars,
            "enforce a separate budget on expanded document text");
        using var cancellation = new CancellationTokenSource();
        int reads = 0;
        bool stopped = false;
        try
        {
            ContentSearch.FindCore(files, Scope, "sample", 2, cancellation.Token, (_, _, _) =>
            { reads++; cancellation.Cancel(); return "sample"; });
        }
        catch (OperationCanceledException) { stopped = true; }
        expect(stopped && reads == 1, "caller cancellation propagates without another read or a stale result");
    }

    private static void CheckLocalFixture(string folder, Action<bool, string> expect)
    {
        string root = Directory.CreateDirectory(Path.Combine(folder, "content-" + Guid.NewGuid().ToString("N"))).FullName;
        string path = Path.Combine(root, "Example.txt");
        try
        {
            File.WriteAllText(path, "Synthetic first line\nUncommon phrase\nOther line");
            var files = FileInventory.Scan([root], default).Files;
            var scope = new SearchFolders { Roots = [root], ContentRoots = [root] };
            expect(ContentSearch.Find(files, scope, "\"uncommon phrase\"", 5, default)
                is { Total: 1, Hits: [{ Preview: "Uncommon phrase" }] }, "read a verified temporary text file");
            File.WriteAllText(path, "The uncommon phrase now appears in changed content.");
            expect(ContentSearch.Find(files, scope, "uncommon", 5, default) is { Total: 0, Skipped: 1 },
                "recheck the file identity and metadata before reading");
        }
        finally { File.Delete(path); Directory.Delete(root); }
    }
}
