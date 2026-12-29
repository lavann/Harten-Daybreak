using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace Daybreak;

internal sealed record FileHit(SearchFile File, string Reason, int Score)
{
    public string? Preview { get; init; }
    internal bool InContents { get; init; }
}
internal sealed record FileMatches(IReadOnlyList<FileHit> Hits, int Total, string? Error)
{
    internal string Engine { get; init; } = "Standard";
}

// Immutable name index. All per-query state, including the bounded result heap,
// belongs to the caller. No filesystem access or pattern execution during search.
internal sealed partial class FileMatcher
{
    private readonly Entry[] _files;
    private readonly record struct Entry(SearchFile File, Name Name, int FolderEnd, int RootStart);
    private readonly record struct Word(int Start, int Length);
    private readonly record struct Name(string Text, int Stem, Word[] Words, ulong Letters);
    private readonly record struct Match(int Score, string Reason);
    internal enum Field { Any, Extension, Folder }
    internal readonly record struct Term(string Text, Field Field, bool Negative, bool Literal, ulong Letters, int Edits);
    private readonly record struct Rank(int Index, int Score, SearchFile File) : IComparable<Rank>
    {
        // The worst retained result sits at the root of the min-heap.
        public int CompareTo(Rank other)
        {
            int order = Score.CompareTo(other.Score);
            if (order == 0) order = File.Modified.CompareTo(other.File.Modified);
            if (order == 0) order = StringComparer.OrdinalIgnoreCase.Compare(other.File.FullPath, File.FullPath);
            if (order == 0) order = StringComparer.Ordinal.Compare(other.File.FullPath, File.FullPath);
            return order != 0 ? order : other.Index.CompareTo(Index);
        }
    }

    internal FileMatcher(IReadOnlyList<SearchFile> files, CancellationToken token, bool native = true)
    {
        token.ThrowIfCancellationRequested();
        if (native && files.Count>0 && NativeFileSearch.Available is { } engine &&
            Packed.Create(engine,files,token) is { } index)
        {
            _packed=index;
            _files=[];
            return;
        }
        _files = new Entry[files.Count];
        for (int i = 0; i < files.Count; i++)
        {
            if ((i & 127) == 0) token.ThrowIfCancellationRequested();
            _files[i] = Prepare(files[i]);
        }
        token.ThrowIfCancellationRequested();
    }

    private FileMatcher(Entry[] files) => _files = files;
    private FileMatcher(Packed packed) { _packed=packed; _files=[]; }
    internal int Count => _packed?.Count ?? _files.Length;
    internal long PackedBytes => _packed?.PayloadBytes ?? 0;
    internal int SharedBlocks(FileMatcher other) => _packed != null && other._packed != null
        ? _packed.SharedWith(other._packed) : 0;

    private static Entry Prepare(SearchFile file)
    {
        string name = file.Name;
        int end = Math.Max(0, file.FullPath.Length - name.Length);
        var root = file.Root.AsSpan().TrimEnd('\\');
        int start = root.Length == 2 ? 3 : root.LastIndexOf('\\') + 1;
        return new(file, Index(name), end, Math.Min(start, end));
    }

    // Preserve immutable prepared names for every untouched file. Ambiguous
    // case variants and unknown removals (possibly directories) require a scan.
    internal FileMatcher? Patch(Dictionary<string, SearchFile?> updates, CancellationToken token)
    {
        if (_packed!=null) return _packed.Patch(updates,token);
        var old = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int added = updates.Values.Count(v => v != null);
        for (int i = 0; i < _files.Length; i++)
        {
            if ((i & 127) == 0) token.ThrowIfCancellationRequested();
            var path = _files[i].File.FullPath;
            if (updates.ContainsKey(path) && !old.Add(path)) return null;
        }
        if (updates.Any(change => change.Value == null && !old.Contains(change.Key))) return null;
        int count = _files.Length - old.Count + added;
        if (count > FileInventory.MaxFiles) return null;
        var next = new Entry[count];
        int write = 0;
        for (int i = 0; i < _files.Length; i++)
        {
            if ((i & 127) == 0) token.ThrowIfCancellationRequested();
            if (!old.Contains(_files[i].File.FullPath)) next[write++] = _files[i];
        }
        foreach (var file in updates.Values)
            if (file != null) next[write++] = Prepare(file);
        return new FileMatcher(next);
    }

    internal FileMatches Find(string query, int limit, CancellationToken token)
    {
        using var cpuScope = DaybreakCpu.Measure(CpuArea.Search);
        token.ThrowIfCancellationRequested();
        if (Parse(query, out var terms) is string error) return new([], 0, error);
        var words = terms.Where(t => !t.Negative && t.Field == Field.Any).ToArray();
        var filters = terms.Where(t => t.Negative || t.Field != Field.Any).ToArray();
        string phrase = words.Length > 1 ? string.Join(' ', words.Select(t => t.Text)) : "";
        if (_packed!=null)
            return _packed.Find(query,words,filters,phrase,limit,token);
        int capacity = Math.Clamp(limit, 0, _files.Length);
        var best = new PriorityQueue<string, Rank>(capacity);
        int total = 0;
        for (int i = 0; i < _files.Length; i++)
        {
            if ((i & 127) == 0) token.ThrowIfCancellationRequested();
            ref readonly var file = ref _files[i];
            if (!Passes(file, filters)) continue;
            Match hit = words.Length == 0 ? new Match(1, filters.Length == 0 ? "Recent" : "Filter") :
                Score(file.Name, words, phrase, file.File.FullPath, file.FolderEnd, file.RootStart);
            if (hit.Score == 0) continue;
            total++;
            if (capacity == 0) continue;
            var rank = new Rank(i, hit.Score, file.File);
            if (best.Count < capacity) best.Enqueue(hit.Reason, rank);
            else best.EnqueueDequeue(hit.Reason, rank);
        }
        var hits = new FileHit[best.Count];
        while (best.TryDequeue(out var reason, out var rank))
        {
            if ((best.Count & 127) == 0) token.ThrowIfCancellationRequested();
            hits[best.Count] = new FileHit(rank.File, reason, rank.Score);
        }
        token.ThrowIfCancellationRequested();
        return new(hits, total, null);
    }

    internal static int NameScore(string name, string query)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(query) || query.Length > 512) return 0;
        // Start calls this per application. Avoid the parser and term arrays for
        // the common case of a single word or abbreviation.
        if (query[0] != '-' && !query.Any(c => char.IsWhiteSpace(c) || c is ':' or '"' or '/' or '\\'))
            return NameMatch(Index(name, file: false), MakeTerm(query.ToUpperInvariant(), Field.Any, false, false)).Score;
        if (Parse(query, out var terms) != null || terms.Any(t => t.Negative || t.Field != Field.Any)) return 0;
        string phrase = terms.Length > 1 ? string.Join(' ', terms.Select(t => t.Text)) : "";
        return Score(Index(name, file: false), terms, phrase, "", 0, 0).Score;
    }

    // A collision in this compact character set can only cause more work,
    // never a false match. Each edit can supply at most one missing character.
    private static ulong Letters(ReadOnlySpan<char> text)
    {
        ulong bits = 0;
        foreach (char c in text) bits |= 1UL << (c & 63);
        return bits;
    }

    private static Name Index(string raw, bool file = true)
    {
        int dot = file ? raw.LastIndexOf('.') : -1;
        int stem = dot > 0 ? dot : raw.Length;
        // Retain word edges before case folding, including XMLReader and v2Beta.
        Span<Word> words = stem <= 256 ? stackalloc Word[stem] : new Word[stem];
        int count = 0, start = -1;
        for (int i = 0; i < stem; i++)
        {
            char c = raw[i];
            bool letter = char.IsLetterOrDigit(c);
            if (start >= 0 && (!letter || char.IsDigit(c) != char.IsDigit(raw[i - 1]) ||
                (char.IsUpper(c) && (char.IsLower(raw[i - 1]) || (i + 1 < stem && char.IsLower(raw[i + 1]))))))
            {
                words[count++] = new(start, i - start);
                start = -1;
            }
            if (letter && start < 0) start = i;
        }
        if (start >= 0) words[count++] = new(start, stem - start);
        string text = raw.ToUpperInvariant();
        return new(text, stem, words[..count].ToArray(), Letters(text));
    }

    internal static string? Parse(string query, out Term[] terms, bool content = false)
    {
        terms = [];
        if (query.Length > 512) return "Use at most 512 characters.";
        var parsed = new List<Term>();
        int i = 0;
        while (i < query.Length)
        {
            if (char.IsWhiteSpace(query[i])) { i++; continue; }
            if (parsed.Count == 32) return "Use at most 32 search terms.";
            bool negative = query[i] == '-' && i + 1 < query.Length && !char.IsWhiteSpace(query[i + 1]);
            if (negative) i++;
            var field = Field.Any;
            if (query.AsSpan(i).StartsWith("ext:", StringComparison.OrdinalIgnoreCase)) { field = Field.Extension; i += 4; }
            else if (query.AsSpan(i).StartsWith("in:", StringComparison.OrdinalIgnoreCase)) { field = Field.Folder; i += 3; }
            bool quoted = i < query.Length && query[i] == '"';
            if (quoted) i++;
            int start = i;
            while (i < query.Length && query[i] != '"' && (quoted || !char.IsWhiteSpace(query[i]))) i++;
            string text = query[start..i];
            if (!content || field != Field.Any) text = text.Replace('/', '\\').ToUpperInvariant();
            if (quoted && i == query.Length) return "Close the quotation mark to search for a phrase.";
            if (quoted) i++;
            if (i < query.Length && !char.IsWhiteSpace(query[i])) return "Separate quoted phrases with spaces.";
            if (string.IsNullOrWhiteSpace(text)) return "Enter a word, folder or extension after the search operator.";
            if (field == Field.Extension)
            {
                if (text[0] == '.') text = text[1..];
                if (text.Length == 0 || text[0] == '.' || text[^1] == '.' || text.Contains("..", StringComparison.Ordinal) ||
                    text.Any(c => !char.IsLetterOrDigit(c) && c is not ('-' or '_' or '+' or '.')))
                    return "Use one extension such as ext:pdf.";
                text = "." + text;
            }
            parsed.Add(MakeTerm(text, field, negative, quoted));
        }
        terms = parsed.ToArray();
        return null;
    }

    private static Term MakeTerm(string text, Field field, bool negative, bool quoted)
    {
        int edits = !quoted && text.Length is >= 4 and <= 48 && text.All(char.IsLetter) ? (text.Length >= 8 ? 2 : 1) : 0;
        return new(text, field, negative, quoted, Letters(text), edits);
    }

    private static bool Passes(in Entry file, Term[] filters)
    {
        foreach (var term in filters)
        {
            bool match = term.Field switch
            {
                Field.Extension => file.Name.Text.Length > term.Text.Length && file.Name.Text.EndsWith(term.Text, StringComparison.Ordinal),
                Field.Folder => file.File.FullPath.AsSpan(0, file.FolderEnd).Contains(term.Text, StringComparison.OrdinalIgnoreCase),
                _ => file.File.FullPath.AsSpan(file.RootStart).Contains(term.Text, StringComparison.OrdinalIgnoreCase)
            };
            if (match == term.Negative) return false;
        }
        return true;
    }

    private static Match Score(in Name name, Term[] words, string phrase, string path, int end, int start)
    {
        if (phrase.Length > 0)
        {
            if (name.Text == phrase) return new(1000, "Exact name");
            if (name.Text.AsSpan(0, name.Stem).SequenceEqual(phrase)) return new(980, "Exact stem");
        }
        int sum = 0, folders = 0;
        Match hit = default;
        foreach (var term in words)
        {
            hit = NameMatch(name, term);
            if (hit.Score == 0)
            {
                // Only literal matches in directories. An implicit path starts
                // at the chosen root's name, excluding unrelated parent folders.
                bool explicitPath = term.Text.Contains('\\');
                var scope = explicitPath ? path.AsSpan() : path.AsSpan(start, end - start);
                if ((!explicitPath && !term.Literal && term.Text.Length < 3) ||
                    !scope.Contains(term.Text, StringComparison.OrdinalIgnoreCase)) return default;
                hit = explicitPath ? new(940, "Path") : new(280, "Folder");
                folders++;
            }
            sum += hit.Score;
        }
        if (words.Length == 1) return hit;
        if (name.Text.Contains(phrase, StringComparison.Ordinal))
            return name.Text.StartsWith(phrase, StringComparison.Ordinal) ? new(930, "Starts with") : new(850, "Phrase");
        return new(sum / words.Length, folders == 0 ? "Matched words" : folders == words.Length ? "Folder" : "Name and folder");
    }

    private static Match NameMatch(in Name name, in Term term)
    {
        string q = term.Text;
        int missing = BitOperations.PopCount(term.Letters & ~name.Letters);
        if (missing > term.Edits) return default;
        if (missing == 0)
        {
            int at = name.Text.IndexOf(q, StringComparison.Ordinal);
            if (at == 0 && q.Length == name.Text.Length) return new(1000, "Exact name");
            if (at == 0 && q.Length == name.Stem) return new(980, "Exact stem");
            if (at == 0) return new(920 - Math.Min(30, name.Text.Length - q.Length), "Starts with");
            if (at > 0)
            {
                int score = 0;
                foreach (var word in name.Words)
                {
                    if (word.Start < at || !name.Text.AsSpan(word.Start).StartsWith(q, StringComparison.Ordinal)) continue;
                    if (q.Length == word.Length) return new(875, "Word");
                    score = 840;
                }
                if (score != 0) return new(score, "Word");
                if (q.Length > 1 || term.Literal) return new(at > name.Stem ? 690 : 755 - Math.Min(at, 40), "Contains");
            }
            if (term.Literal) return default;
            if (q.Length >= 2 && name.Words.Length >= q.Length)
            {
                for (int first = 0; first <= name.Words.Length - q.Length; first++)
                {
                    int matched = 0;
                    while (matched < q.Length && name.Text[name.Words[first + matched].Start] == q[matched]) matched++;
                    if (matched == q.Length)
                        return new(name.Words.Length == matched ? 820 : 785, "Initials");
                }
            }
        }
        if (term.Edits > 0)
        {
            var stem = name.Text.AsSpan(0, name.Stem);
            if (Near(q, stem, 1)) return new(680, "Similar spelling");
            bool near = term.Edits == 2 && Near(q, stem, 2);
            foreach (var word in name.Words)
            {
                var part = name.Text.AsSpan(word.Start, word.Length);
                if (part.Length == stem.Length || Math.Abs(part.Length - q.Length) > term.Edits) continue;
                if (Near(q, part, 1)) return new(670, "Similar spelling");
                near |= term.Edits == 2 && Near(q, part, 2);
            }
            if (near) return new(600, "Similar spelling");
        }
        if (missing != 0 || q.Length is < 3 or > 64) return default;
        return Subsequence(name, q);
    }

    // At most two edits. Skip a common prefix, then try a substitution,
    // deletion, insertion or adjacent transposition at the first mismatch.
    private static bool Near(ReadOnlySpan<char> a, ReadOnlySpan<char> b, int remaining)
    {
        if (Math.Abs(a.Length - b.Length) > remaining) return false;
        if (remaining == 0) return a.SequenceEqual(b);
        int i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        a = a[i..];
        b = b[i..];
        if (a.IsEmpty || b.IsEmpty) return a.Length + b.Length <= remaining;
        remaining--;
        return Near(a[1..], b[1..], remaining) || Near(a[1..], b, remaining) ||
            Near(a, b[1..], remaining) || (a.Length > 1 && b.Length > 1 &&
            a[0] == b[1] && a[1] == b[0] && Near(a[2..], b[2..], remaining));
    }

    private static Match Subsequence(in Name name, string q)
    {
        var stem = name.Text.AsSpan(0, name.Stem);
        int best = 0, word = 0, maxGaps = Math.Min(18, q.Length * 2 - 2);
        int stride = Math.Min(7, maxGaps) + 1;
        for (int start = 0; start <= stem.Length - q.Length; start++)
        {
            if (stem[start] != q[0]) continue;
            while (word < name.Words.Length && name.Words[word].Start < start) word++;
            bool boundary = start == 0 || (word < name.Words.Length && name.Words[word].Start == start);
            if (!boundary && q.Length == 3) continue;
            int offset = start + 1, adjacent = 0, matched = 1;
            while (matched < q.Length)
            {
                int gap = stem.Slice(offset, Math.Min(stride, stem.Length - offset)).IndexOf(q[matched]);
                if (gap < 0) break;
                if (gap == 0) adjacent++;
                offset += gap + 1;
                matched++;
            }
            int gaps = offset - start - matched;
            if (matched != q.Length || gaps > maxGaps || (!boundary && adjacent < 2)) continue;
            int score = 460 + (boundary ? 65 : 0) + Math.Min(45, adjacent * 9) - gaps * 8 - Math.Min(start, 30);
            best = Math.Max(best, score);
        }
        return best == 0 ? default : new(best, "Letters in order");
    }
}
