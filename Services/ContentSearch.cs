using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading;

namespace Daybreak;

internal sealed record ContentMatches(IReadOnlyList<FileHit> Hits, int Total, int Inspected, int Skipped,
    bool Truncated, string? Error);

// One user query, one bounded pass. Keep only the winning snippets, never a text index.
internal static class ContentSearch
{
    internal const int MaxFiles = 1000, MaxSourceBytes = 32 * 1024 * 1024, MaxChars = 16 * 1024 * 1024;
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(1500);
    private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;
    private static readonly SearchValues<string> Sensitive = SearchValues.Create(
        ["password", "passwd", "secret", "credential", "token", "api_key", "api-key", "apikey", "api key",
         "authorization:", "bearer ", "private key", "private_key", "connectionstring", "github_pat_", "ghp_",
         "-----BEGIN ", "pwd=", "sk-proj-", "access_key", "client_id"], IgnoreCase);

    internal static bool CanSearch(string query) =>
        FileMatcher.Parse(query, out var terms, content: true) == null && HasText(terms);

    private static bool HasText(FileMatcher.Term[] terms)
    {
        foreach (var term in terms)
        {
            if (term.Negative || term.Field != FileMatcher.Field.Any) continue;
            int count = 0;
            foreach (var rune in term.Text.EnumerateRunes())
                if (!Rune.IsWhiteSpace(rune) && !Rune.IsControl(rune) && ++count >= 3) return true;
        }
        return false;
    }

    internal static ContentMatches Find(IReadOnlyList<SearchFile> files, SearchFolders scope, string query,
        int limit, CancellationToken token) => FindCore(files, scope, query, limit, token, FileText.Read);

    internal static ContentMatches FindCore(IReadOnlyList<SearchFile> files, SearchFolders scope, string query,
        int limit, CancellationToken token, Func<SearchFile, SearchFolders, CancellationToken, string?> read)
    {
        using var cpuScope = DaybreakCpu.Measure(CpuArea.Search);
        token.ThrowIfCancellationRequested();
        if (FileMatcher.Parse(query, out var terms, content: true) is string error)
            return new([], 0, 0, 0, false, error);
        if (!HasText(terms) || scope.ContentRoots.Length == 0 || files.Count == 0)
            return new([], 0, 0, 0, false, null);

        long start = Stopwatch.GetTimestamp();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(Budget);
        string[] Words(bool negative) => terms.Where(t => t.Field == FileMatcher.Field.Any && t.Negative == negative)
            .Select(t => t.Text).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string[] positive = Words(false), negative = Words(true);
        string phrase = string.Join(' ', positive);
        var filters = terms.Where(t => t.Field != FileMatcher.Field.Any || t.Negative)
            .Select(t => t with { Text = t.Text.Replace('/', '\\') }).ToArray();
        var recent = new PriorityQueue<SearchFile, SearchFile>(Math.Min(files.Count, MaxFiles), Newest);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var best = new PriorityQueue<FileHit, (int Score, int Order)>();
        int inspected = 0, skipped = 0, total = 0, chars = 0;
        long bytes = 0;
        bool truncated = false;
        limit = Math.Clamp(limit, 0, MaxFiles);
        try
        {
            for (int i = 0; i < files.Count; i++)
            {
                if ((i & 127) == 0) budget.Token.ThrowIfCancellationRequested();
                var file = files[i];
                if (truncated && recent.TryPeek(out var oldest, out _) && Newest.Compare(file, oldest) <= 0) continue;
                if (file.Size is <= 0 or > FileText.MaxBytes || !InScope(file.FullPath, scope) ||
                    !Passes(file, filters) || !FileText.Supported(file)) continue;
                if (recent.Count < MaxFiles) recent.Enqueue(file, file);
                else { recent.EnqueueDequeue(file, file); truncated = true; }
            }
            var candidates = new SearchFile[recent.Count];
            while (recent.TryDequeue(out var file, out _)) candidates[recent.Count] = file;
            for (int i = 0; i < candidates.Length; i++)
            {
                budget.Token.ThrowIfCancellationRequested();
                var file = candidates[i];
                if (!seen.Add(file.FullPath) || !scope.AllowsContent(file.FullPath)) continue;
                // Reserve a full decoder allowance before the read. Compressed
                // XML can produce far more text than the size of its source.
                if (Stopwatch.GetElapsedTime(start) >= Budget || chars > MaxChars - FileText.MaxChars ||
                    bytes + file.Size > MaxSourceBytes) { truncated = true; break; }
                bytes += file.Size;
                string? text;
                try { text = read(file, scope, budget.Token); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                    SecurityException or NotSupportedException) { text = null; }
                budget.Token.ThrowIfCancellationRequested();
                if (text == null || text.Length > FileText.MaxChars)
                {
                    // A failed decoder may already have consumed its allowance.
                    chars += FileText.MaxChars;
                    skipped++;
                    continue;
                }
                inspected++;
                chars += text.Length;
                int score = Match(text, positive, negative, phrase, out int at);
                if (score == 0) continue;
                total++;
                if (limit == 0 || (best.Count == limit && best.TryPeek(out _, out var low) && low.Score >= score))
                    continue;
                if (best.Count == limit) best.Dequeue();
                best.Enqueue(new FileHit(file, "Contents", score) { InContents = true, Preview = Snippet(text, at) }, (score, -i));
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && budget.IsCancellationRequested)
        {
            truncated = true;
        }
        token.ThrowIfCancellationRequested();
        var hits = new FileHit[best.Count];
        while (best.TryDequeue(out var hit, out _)) hits[best.Count] = hit;
        return new(hits, total, inspected, skipped, truncated, null);
    }

    private static readonly IComparer<SearchFile> Newest = Comparer<SearchFile>.Create((a, b) =>
    {
        int age = a.Modified.CompareTo(b.Modified);
        if (age != 0) return age;
        int name = StringComparer.OrdinalIgnoreCase.Compare(b.FullPath, a.FullPath);
        return name != 0 ? name : StringComparer.Ordinal.Compare(b.FullPath, a.FullPath);
    });

    // Cheap rejection over canonical inventory names. This never grants access:
    // the selected candidates must still pass AllowsContent and FileText.Read.
    private static bool InScope(string file, SearchFolders scope)
    {
        static bool Below(string path, string[] roots)
        {
            foreach (string root in roots)
                if (path.Length > root.Length && path[root.Length] == '\\' && path.StartsWith(root, IgnoreCase))
                    return true;
            return false;
        }
        return Below(file, scope.ContentRoots) && Below(file, scope.Roots) &&
            !Below(file, scope.ContentExcluded) && !Below(file, scope.Excluded);
    }

    private static bool Passes(SearchFile file, FileMatcher.Term[] filters)
    {
        if (filters.Length == 0) return true;
        var path = file.FullPath.AsSpan();
        int dir = path.LastIndexOf('\\') + 1;
        int root = Math.Min(dir, file.Root.AsSpan().TrimEnd('\\').LastIndexOf('\\') + 1);
        foreach (var term in filters)
        {
            bool match = term.Field switch
            {
                FileMatcher.Field.Extension => path.Length - dir > term.Text.Length && path.EndsWith(term.Text, IgnoreCase),
                FileMatcher.Field.Folder => path[..dir].Contains(term.Text, IgnoreCase),
                _ => path[root..].Contains(term.Text, IgnoreCase)
            };
            if (match == term.Negative) return false;
        }
        return true;
    }

    private static int Match(string text, string[] words, string[] exclusions, string phrase, out int at)
    {
        // All content terms are literal. Prefer the whole phrase, then words
        // close together. Scores remain below even an implicit directory match.
        at = text.IndexOf(phrase, IgnoreCase);
        int score = 230;
        if (at < 0)
        {
            if (words.Length == 1) return 0;
            at = text.Length;
            int end = 0;
            foreach (string word in words)
            {
                int index = text.IndexOf(word, IgnoreCase);
                if (index < 0) return 0;
                at = Math.Min(at, index);
                end = Math.Max(end, index + word.Length);
            }
            score = end - at <= 144 ? 200 : 170;
        }
        foreach (string word in exclusions)
            if (text.Contains(word, IgnoreCase)) return 0;
        return score + (at == 0 ? 10 : at < 160 ? 5 : 0);
    }

    private static string? Snippet(string text, int at)
    {
        if (text.AsSpan().IndexOfAny(Sensitive) >= 0) return null;
        int start = Math.Max(0, at - 44);
        int end = Math.Min(text.Length, start + 160);
        // Keep the excerpt on the matched line to avoid exposing neighbouring fields.
        int previous = text.AsSpan(start, at - start).LastIndexOfAny('\r', '\n');
        if (previous >= 0) start += previous + 1;
        int next = text.AsSpan(at, end - at).IndexOfAny('\r', '\n');
        if (next >= 0) end = at + next;
        if (start < end && char.IsLowSurrogate(text[start])) start++;
        if (end > start && char.IsHighSurrogate(text[end - 1])) end--;
        var span = text.AsSpan(start, end - start).Trim();
        if (span.IsEmpty || span.Contains('@')) return null;
        int run = 0;
        foreach (char c in span)
        {
            run = char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? run + 1 : 0;
            if (run >= 32 || (char.IsControl(c) && c != '\t') || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)
                return null;
        }
        return (previous < 0 && start > 0 ? "…" : "") + span.ToString().Replace('\t', ' ') +
            (next < 0 && end < text.Length ? "…" : "");
    }
}
