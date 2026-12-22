using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

internal sealed record FilePage(FileMatches Matches, int Count, int Skipped, int Excluded, bool Truncated)
{
    internal Guid GenerationId { get; init; }
}

// One immutable index for the selected folders. Watchers only mark it dirty.
// Scans run on demand, outside the dispatcher, and never write index data to disk.
internal sealed class FileSearchCache : IDisposable
{
    private sealed record Index(FileMatcher Matcher, int Count, int Skipped, int Excluded, bool Truncated,
        IReadOnlyList<SearchFile> Candidates);
    private readonly object _gate = new();
    private readonly SemaphoreSlim _contentReader = new(1, 1);
    private Generation? _current;
    private long _lastUse;
    private bool _disposed;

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
            if (refresh || _current == null || !Same(_current.Scope, folders) || _current.Stale ||
                _current.Ready.IsFaulted || _current.Ready.IsCanceled)
            {
                _current?.Dispose();
                _current = new Generation(folders);
            }
            generation = _current;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token, generation.Token);
        var cancel = request.Token;
        var index = await generation.Ready.WaitAsync(cancel).ConfigureAwait(false);
        var hits = includeNames
            ? await Task.Run(() => index.Matcher.Find(query, limit, cancel), cancel).ConfigureAwait(false)
            : new FileMatches([], 0, FileMatcher.Parse(query, out _, content: true));
        cancel.ThrowIfCancellationRequested();
        return new(hits, index.Count, index.Skipped, index.Excluded, index.Truncated) { GenerationId = generation.Id };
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
        private readonly List<FileSystemWatcher> _watchers = [];
        private readonly CancellationTokenSource _stop = new();
        private long _dirty, _completed;
        private bool _watchFailed;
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
            Ready = Task.Run(Build, Token);
        }

        internal bool Stale
        {
            get
            {
                if (!Ready.IsCompletedSuccessfully) return false;
                long now = Environment.TickCount64;
                long age = now - _completed;
                // Changes can arrive in bursts. Don't keep rescanning a busy build tree.
                long dirty = Interlocked.Read(ref _dirty);
                long cooldown = Ready.Result.Count < 10000 ? 3000 : 15000;
                return age >= (_watchFailed ? 30000 : 300000) ||
                    (dirty != 0 && age >= cooldown && (now - dirty >= 900 || age >= 60000));
            }
        }

        private Index Build()
        {
            try
            {
                foreach (string root in Scope.Roots)
                {
                    Token.ThrowIfCancellationRequested();
                    if (!FileInventory.SafeRoot(root)) { _watchFailed = true; continue; }
                    Watch(root);
                }
                var scan = FileInventory.Scan(Scope.Roots, Token, Scope.Excluded);
                Token.ThrowIfCancellationRequested();
                var matcher = new FileMatcher(scan.Files, Token);
                var candidates = new List<SearchFile>();
                if (Scope.ContentRoots.Length != 0)
                    foreach (var file in scan.Files)
                    {
                        Token.ThrowIfCancellationRequested();
                        if (Scope.ContentSelected(file.FullPath) && FileText.Supported(file)) candidates.Add(file);
                    }
                _completed = Environment.TickCount64;
                return new(matcher, scan.Files.Count, scan.Skipped, scan.Excluded, scan.Truncated, candidates);
            }
            catch
            {
                StopWatching();
                throw;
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
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                };
                watcher.Created += Dirty;
                watcher.Deleted += Dirty;
                watcher.Changed += Dirty;
                watcher.Renamed += Dirty;
                watcher.Error += Dirty;
                watcher.EnableRaisingEvents = true;
                lock (_watchers)
                {
                    if (!Token.IsCancellationRequested) { _watchers.Add(watcher); watcher = null; }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
                InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
            { _watchFailed = true; }
            finally { watcher?.Dispose(); }
        }

        private void Dirty(object sender, EventArgs e)
        {
            if (e is FileSystemEventArgs file && Ignored(file.FullPath) &&
                (e is not RenamedEventArgs rename || Ignored(rename.OldFullPath))) return;
            Interlocked.Exchange(ref _dirty, Environment.TickCount64);
        }

        private bool Ignored(string path)
        {
            foreach (string folder in Scope.Excluded)
                if (path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
                    path.Length > folder.Length && path[folder.Length] == '\\' &&
                    path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private void StopWatching()
        {
            lock (_watchers)
            {
                foreach (var watcher in _watchers) watcher.Dispose();
                _watchers.Clear();
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            StopWatching();
            _stop.Dispose();
        }
    }
}
