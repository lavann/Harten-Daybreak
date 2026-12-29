using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

internal sealed record FilePage(FileMatches Matches, int Count, int Skipped, int Excluded, bool Truncated)
{
    internal Guid GenerationId { get; init; }
    internal string Engine => Matches.Engine;
    internal double QueryMilliseconds { get; init; } = -1;
}

internal sealed record SearchIndexStats(int Files, int Watchers, bool Building, bool Incremental,
    int Changes, double Milliseconds)
{
    internal string Engine { get; init; } = "";
    internal long PackedBytes { get; init; }
    internal double QueryMilliseconds { get; init; } = -1;
}

// One immutable index for the selected folders. Watchers only queue paths.
// Scans run on demand, outside the dispatcher, and never write index data to disk.
internal sealed class FileSearchCache : IDisposable
{
    private sealed record Index(FileMatcher Matcher, int Count, int Skipped, int Excluded, bool Truncated,
        IReadOnlyList<SearchFile> Candidates, int Entries, int Characters, IReadOnlySet<string> Directories);
    private sealed record Change(string Path, bool Topology);
    private readonly object _gate = new();
    private readonly SemaphoreSlim _contentReader = new(1, 1);
    private Generation? _current;
    private long _lastUse;
    private bool _disposed;

    internal SearchIndexStats Stats
    {
        get { lock (_gate) return _current?.Stats ?? new(0, 0, false, false, 0, 0); }
    }

    internal bool NeedsRefresh
    {
        get { lock (_gate) return _current?.Stale == true; }
    }

    internal static bool Same(SearchFolders a, SearchFolders b) =>
        a.Roots.SequenceEqual(b.Roots, StringComparer.OrdinalIgnoreCase) &&
        a.Excluded.SequenceEqual(b.Excluded, StringComparer.OrdinalIgnoreCase) &&
        a.ContentRoots.SequenceEqual(b.ContentRoots, StringComparer.OrdinalIgnoreCase) &&
        a.ContentExcluded.SequenceEqual(b.ContentExcluded, StringComparer.OrdinalIgnoreCase);

    internal async Task<FilePage> FindAsync(SearchFolders folders, string query, int limit,
        bool refresh, CancellationToken token, bool includeNames = true)
    {
        token.ThrowIfCancellationRequested();
        Generation generation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _lastUse = Environment.TickCount64;
            if (refresh || _current == null || !Same(_current.Scope, folders) ||
                _current.Ready.IsFaulted || _current.Ready.IsCanceled)
            {
                _current?.Dispose();
                _current = new Generation(folders);
            }
            else if (_current.Stale) _current = _current.Renew();
            generation = _current;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token, generation.Token);
        var cancel = request.Token;
        var index = await generation.Ready.WaitAsync(cancel).ConfigureAwait(false);
        long started=Stopwatch.GetTimestamp();
        var hits = includeNames
            ? await Task.Run(() => index.Matcher.Find(query, limit, cancel), cancel).ConfigureAwait(false)
            : new FileMatches([], 0, FileMatcher.Parse(query, out _, content: true));
        cancel.ThrowIfCancellationRequested();
        double elapsed=includeNames && hits.Error==null ? Stopwatch.GetElapsedTime(started).TotalMilliseconds : -1;
        if (elapsed>=0) generation.Measured(hits.Engine,elapsed);
        return new(hits,index.Count,index.Skipped,index.Excluded,index.Truncated)
            { GenerationId=generation.Id,QueryMilliseconds=elapsed };
    }

    // An explicit second stage. The cache retains metadata only. A cancelled
    // read must finish before a newer query starts touching file contents.
    internal async Task<ContentMatches> FindContentsAsync(FilePage page, SearchFolders folders,
        string query, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Generation generation;
        lock (_gate)
        {
            if (_disposed || _current == null || _current.Id != page.GenerationId ||
                !Same(_current.Scope, folders)) throw new OperationCanceledException();
            generation = _current;
            _lastUse = Environment.TickCount64;
        }
        if (generation.Scope.ContentRoots.Length == 0 || !ContentSearch.CanSearch(query))
            return new([], 0, 0, 0, false, null);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token, generation.Token);
        var cancel = request.Token;
        var index = await generation.Ready.WaitAsync(cancel).ConfigureAwait(false);
        await _contentReader.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var hits = await Task.Run(() => ContentSearch.Find(index.Candidates, generation.Scope, query, limit, cancel),
                cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            return hits;
        }
        finally { _contentReader.Release(); }
    }

    // Called only with Start closed. No timer or dedicated thread for cache maintenance.
    internal void TrimIdle(long now)
    {
        lock (_gate)
            if (_current != null && now - _lastUse >= 300000) Clear();
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _current?.Dispose();
            _current = null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            Clear();
        }
    }

    private sealed class Generation : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Journal _journal;
        private long _completed;
        private int _changes;
        private double _milliseconds;
        private sealed record Timing(string Engine,double Milliseconds);
        private volatile Timing _timing=new("",-1);
        internal void Measured(string engine,double duration) => _timing=new(engine,duration);
        internal SearchIndexStats Stats
        {
            get
            {
                var timing=_timing;
                return Ready.IsCompletedSuccessfully
                    ? new(Ready.Result.Count,_journal.Count,false,_changes>0,_changes,_milliseconds)
                        {Engine=timing.Engine,QueryMilliseconds=timing.Milliseconds,PackedBytes=Ready.Result.Matcher.PackedBytes}
                    : new(0,_journal.Count,!Ready.IsCompleted,false,0,0);
            }
        }
        internal SearchFolders Scope { get; }
        internal Guid Id { get; } = Guid.NewGuid();
        internal CancellationToken Token { get; }
        internal Task<Index> Ready { get; }

        internal Generation(SearchFolders scope)
        {
            Scope = scope with
            {
                Roots = scope.Roots.ToArray(), Excluded = scope.Excluded.ToArray(),
                ContentRoots = scope.ContentRoots.ToArray(), ContentExcluded = scope.ContentExcluded.ToArray()
            };
            Token = _stop.Token;
            _journal = new Journal(Scope);
            Ready = Task.Run(() => Build(null, null), Token);
        }

        private Generation(SearchFolders scope, Journal journal, Index prior, Change[] changed)
        {
            Scope = scope;
            Token = _stop.Token;
            _journal = journal;
            Ready = Task.Run(() => Build(prior, changed), Token);
        }

        internal bool Stale => Ready.IsCompletedSuccessfully && _journal.Due(_completed);

        // Transfer the journal under the cache lock so changes during a
        // refresh remain queued, and cancel readers of the old snapshot.
        internal Generation Renew()
        {
            if (_journal.Take() is { } paths)
            {
                _stop.Cancel();
                _stop.Dispose();
                return new Generation(Scope, _journal, Ready.Result, paths);
            }
            Dispose();
            return new Generation(Scope);
        }

        private bool Candidate(SearchFile file) => Scope.ContentSelected(file.FullPath) && FileText.Supported(file);

        private Index? Patch(Index previous, Change[] paths)
        {
            if (previous.Truncated) return null;
            int chars = previous.Characters, entries = previous.Entries;
            var updates = new Dictionary<string, SearchFile?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, topology) in paths)
            {
                Token.ThrowIfCancellationRequested();
                // Windows often reports the parent's modification time as
                // well as the child. The child check verifies every ancestor.
                if (previous.Directories.Contains(path))
                {
                    if (topology || previous.Skipped != 0 || !paths.Any(p => p.Path.Length > path.Length &&
                        p.Path[path.Length] == '\\' && p.Path.StartsWith(path, StringComparison.OrdinalIgnoreCase)))
                        return null;
                    continue;
                }
                if (!FileInventory.TryRefresh(path, Scope, out var row)) return null;
                // Conservative accounting. A fresh scan resets these bounds.
                if (row != null && !FileInventory.WithinBudget(++entries, chars += path.Length)) return null;
                updates[path] = row;
            }
            var matcher = previous.Matcher.Patch(updates, Token);
            if (matcher == null) return null;
            var candidates = new List<SearchFile>();
            if (Scope.ContentRoots.Length != 0)
            {
                foreach (var file in previous.Candidates)
                {
                    Token.ThrowIfCancellationRequested();
                    if (!updates.ContainsKey(file.FullPath)) candidates.Add(file);
                }
                foreach (var file in updates.Values)
                    if (file != null && Candidate(file)) candidates.Add(file);
            }
            _changes = updates.Count;
            return previous with { Matcher = matcher, Count = matcher.Count, Candidates = candidates,
                Entries = entries, Characters = chars };
        }

        private Index Build(Index? previous, Change[]? paths)
        {
            using var cpuScope = DaybreakCpu.Measure(CpuArea.Index);
            long start = Stopwatch.GetTimestamp();
            try
            {
                if (previous == null) _journal.Start(Token);
                else if (Patch(previous, paths!) is { } patch) return patch;
                var scan = FileInventory.Scan(Scope.Roots, Token, Scope.Excluded);
                Token.ThrowIfCancellationRequested();
                var matcher = new FileMatcher(scan.Files, Token);
                var candidates = new List<SearchFile>();
                if (Scope.ContentRoots.Length != 0)
                    foreach (var file in scan.Files)
                    {
                        Token.ThrowIfCancellationRequested();
                        if (Candidate(file)) candidates.Add(file);
                    }
                return new(matcher, scan.Files.Count, scan.Skipped, scan.Excluded, scan.Truncated,
                    candidates, scan.Entries, scan.PathChars, scan.Directories);
            }
            catch { _journal.Dispose(); throw; }
            finally
            {
                _completed = Environment.TickCount64;
                _milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _journal.Dispose();
            _stop.Dispose();
        }
    }

    private sealed class Journal(SearchFolders scope) : IDisposable
    {
        private readonly List<FileSystemWatcher> _watchers = [];
        private readonly Dictionary<string,Change> _paths = new(StringComparer.OrdinalIgnoreCase);
        private readonly long _started = Environment.TickCount64;
        private long _dirty;
        private volatile bool _watchFailed;
        private bool _overflow, _disposed;
        internal int Count { get { lock (_watchers) return _watchers.Count; } }

        internal bool Due(long completed)
        {
            long now = Environment.TickCount64;
            long age = now - completed;
            long dirty = Interlocked.Read(ref _dirty);
            return now - _started >= (_watchFailed ? 30000 : 300000) ||
                (dirty != 0 && age >= 500 && (now - dirty >= 250 || age >= 10000));
        }

        internal Change[]? Take()
        {
            lock (_paths)
            {
                if (_overflow || _watchFailed || _paths.Count == 0 || Environment.TickCount64 - _started >= 300000)
                    return null;
                var paths = _paths.Values.ToArray();
                _paths.Clear();
                Interlocked.Exchange(ref _dirty, 0);
                return paths;
            }
        }

        internal void Start(CancellationToken token)
        {
            foreach (string root in scope.Roots.Take(SearchFolders.RootLimit).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if (Ignored(root) || !FileInventory.SafeRoot(root)) { _watchFailed = true; continue; }
                Watch(root);
            }
        }

        private void Watch(string root)
        {
            FileSystemWatcher? watcher = null;
            try
            {
                watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite |
                        NotifyFilters.Attributes | NotifyFilters.Size
                };
                watcher.Created += Dirty;
                watcher.Deleted += Dirty;
                watcher.Changed += Dirty;
                watcher.Renamed += Dirty;
                watcher.Error += Dirty;
                watcher.EnableRaisingEvents = true;
                lock (_watchers)
                {
                    if (!_disposed) { _watchers.Add(watcher); watcher = null; }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
                InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
            { _watchFailed = true; }
            finally { watcher?.Dispose(); }
        }

        private void Dirty(object sender, EventArgs e)
        {
            lock (_paths)
            {
                if (e is ErrorEventArgs) _overflow = _watchFailed = true;
                else if (e is FileSystemEventArgs file)
                {
                    if (e is RenamedEventArgs rename) Add(rename.OldFullPath, true);
                    Add(file.FullPath, file.ChangeType != WatcherChangeTypes.Changed);
                }
                if (_overflow || _paths.Count > 0) Interlocked.Exchange(ref _dirty, Environment.TickCount64);
            }
        }

        private void Add(string path, bool topology)
        {
            if (_overflow || Ignored(path)) return;
            if (_paths.Count >= 128 || path.Length > 1024) { _overflow = true; _paths.Clear(); return; }
            _paths[path] = new(path, topology || _paths.GetValueOrDefault(path)?.Topology == true);
        }

        private bool Ignored(string path)
        {
            foreach (string folder in scope.Excluded)
                if (path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
                    path.Length > folder.Length && path[folder.Length] == '\\' &&
                    path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public void Dispose()
        {
            lock (_watchers)
            {
                _disposed = true;
                foreach (var watcher in _watchers) watcher.Dispose();
                _watchers.Clear();
            }
        }
    }
}
