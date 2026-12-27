using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;

namespace Daybreak;

// Notifications are hints. Only the existing provider readers decide which
// records, questions and statuses to expose. No event supplies a path to open.
internal sealed class AgentWatch : IDisposable
{
    private enum Source { Codex, Claude, Export }
    private const int QuietMs=225, MaxWaitMs=1000;
    private readonly object _gate=new();
    private readonly Action _changed;
    private readonly string _codexHome, _claudeHome;
    private readonly Dictionary<Source,FileSystemWatcher> _watches=[];
    private HashSet<Guid> _codex=[], _claude=[];
    private bool _latest, _disposed, _rediscover;
    private Timer? _timer;
    private long _first, _last;
    private int _version;

    internal AgentWatch(Action changed,string? codexHome=null,string? claudeHome=null)
    {
        _changed=changed;
        _codexHome=codexHome ?? AgentPulse.LocalHome;
        _claudeHome=claudeHome ?? ClaudeCodeProvider.LocalHome;
    }

    internal bool Running { get { lock (_gate) return _watches.Count!=0; } }
    internal bool Partial
    {
        get
        {
            lock (_gate)
                return _watches.Count<(_codex.Count>0 ? 1 : 0)+(_claude.Count>0 || _latest ? 2 : 0);
        }
    }

    internal void Configure(IEnumerable<string> selected,bool privacy)
    {
        var codex=new HashSet<Guid>();
        var claude=new HashSet<Guid>();
        bool latest=false;
        if (!privacy)
            foreach (var id in selected.Where(AgentProviders.ValidId).Distinct().Take(100))
            {
                if (id=="claude:latest") latest=true;
                else if (id.StartsWith("claude:",StringComparison.Ordinal))
                {
                    if (Guid.TryParseExact(id.AsSpan(7),"D",out var key) && key!=Guid.Empty) claude.Add(key);
                }
                else if (Guid.TryParseExact(id,"D",out var key)) codex.Add(key);
            }
        lock (_gate)
        {
            if (_disposed) return;
            if (_latest!=latest || !_codex.SetEquals(codex) || !_claude.SetEquals(claude))
            {
                Stop();
                _codex=codex;
                _claude=claude;
                _latest=latest;
            }
            Arm();
        }
    }

    // Called by the normal refresh path, after its overlapping-read guard.
    // Retry missing roots here rather than watching their parents indefinitely.
    internal void Prepare(AgentProviders providers)
    {
        lock (_gate)
        {
            if (_disposed) return;
            Arm();
            if (!_rediscover) return;
            _rediscover=false;
            providers.InvalidateCodex();
        }
    }

    private void Arm()
    {
        if (_codex.Count!=0) Watch(Source.Codex,_codexHome,"sessions","rollout-*.jsonl");
        if (_claude.Count!=0 || _latest)
        {
            Watch(Source.Claude,_claudeHome,"projects","*.jsonl");
            Watch(Source.Export,_claudeHome,"",ClaudeCodeProvider.Export);
        }
    }

    private void Watch(Source kind,string home,string child,string filter)
    {
        FileSystemWatcher? watcher=null;
        try
        {
            if (_watches.TryGetValue(kind,out var old))
            {
                if (old.EnableRaisingEvents && Directory.Exists(old.Path)) return;
                _watches.Remove(kind);
                old.Dispose();
            }
            if (home.Length<=3) return;
            string path=Path.Combine(home,child);
            if (!WorkspaceTarget.AvailableFolder(path)) return;
            watcher=new FileSystemWatcher(path,filter)
            {
                IncludeSubdirectories=kind!=Source.Export,
                NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite|NotifyFilters.Size
            };
            watcher.Created+=Changed;
            watcher.Deleted+=Changed;
            watcher.Changed+=Changed;
            watcher.Renamed+=Changed;
            watcher.Error+=Failed;
            watcher.EnableRaisingEvents=true;
            _watches.Add(kind,watcher);
            watcher=null;
            if (kind==Source.Codex) _rediscover=true;

            void Changed(object sender,FileSystemEventArgs args)
            {
                lock (_gate)
                {
                    if (sender!=_watches.GetValueOrDefault(kind) ||
                        (!Selected(kind,args.Name) && !(args is RenamedEventArgs rename && Selected(kind,rename.OldName))))
                        return;
                    if (kind==Source.Codex && args.ChangeType!=WatcherChangeTypes.Changed) _rediscover=true;
                    Signal();
                }
            }
            void Failed(object sender,ErrorEventArgs args)
            {
                lock (_gate)
                {
                    if (sender!=_watches.GetValueOrDefault(kind)) return;
                    _watches.Remove(kind);
                    ((FileSystemWatcher)sender).Dispose();
                    if (kind==Source.Codex) _rediscover=true;
                    Signal();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or InvalidOperationException or Win32Exception or SecurityException)
        { /* This provider continues to use ordinary scheduled readings. */ }
        finally { watcher?.Dispose(); }
    }

    private bool Selected(Source source,string? path)
    {
        if (source==Source.Export) return string.Equals(path,ClaudeCodeProvider.Export,StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(path) || !path.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase)) return false;
        var stem=Path.GetFileNameWithoutExtension(path.AsSpan());
        if (source==Source.Codex)
            return stem.Length>=44 && stem.StartsWith("rollout-",StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParseExact(stem[^36..],"D",out var id) && _codex.Contains(id) &&
                path.Count(c=>c is '\\' or '/')<=5;
        // Claude subagent logs and job files are not top-level project sessions.
        return stem.Length==36 && Guid.TryParseExact(stem,"D",out var session) && session!=Guid.Empty &&
            (_latest || _claude.Contains(session)) && path.Count(c=>c is '\\' or '/')==1;
    }

    private void Signal()
    {
        _last=Environment.TickCount64;
        if (_timer!=null) return;
        _first=_last;
        _timer=new Timer(Flush,_version,QuietMs,Timeout.Infinite);
    }

    private void Flush(object? version)
    {
        lock (_gate)
        {
            if (_disposed || _timer==null || !Equals(_version,version)) return;
            long now=Environment.TickCount64;
            long remaining=Math.Min(QuietMs-(now-_last),MaxWaitMs-(now-_first));
            if (remaining>0) { _timer.Change((int)remaining,Timeout.Infinite); return; }
            _timer.Dispose();
            _timer=null;
        }
        try { _changed(); }
        catch (InvalidOperationException) { /* Dispatcher shutdown during delivery. */ }
    }

    private void Stop()
    {
        _version++;
        _timer?.Dispose();
        _timer=null;
        foreach (var watcher in _watches.Values) watcher.Dispose();
        _watches.Clear();
        _codex.Clear();
        _claude.Clear();
        _rediscover=_latest=false;
    }

    public void Dispose()
    {
        lock (_gate) { _disposed=true; Stop(); }
    }
}
