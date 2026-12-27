using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Daybreak;

internal sealed record BriefingStamp(string Id, string State, DateTimeOffset At);

// A bounded index of provider observations. Titles, messages, question keys,
// paths and suggested actions never enter the on-disk representation.
internal sealed class BriefingHistory(string? folder)
{
    internal const string FileName = "briefing.json";
    internal const int Limit = 512;
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMinutes(5);
    private sealed record Document(int Version, DateTimeOffset? Since, BriefingStamp[] Entries);
    private static readonly JsonSerializerOptions Format = new()
    {
        MaxDepth = 4, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };

    private HashSet<string> _selection = new(StringComparer.Ordinal);
    private BriefingStamp[] _entries = [];
    private DateTimeOffset? _since;
    private DateTimeOffset _checked, _lastWrite;
    private byte[]? _original;
    private bool _loaded, _dirty, _private = true;
    private string? _error;
    internal DateTimeOffset? Since => _private ? null : _since;
    internal IReadOnlyList<BriefingStamp> Entries => _private ? [] : _entries;
    internal string? Error => _private ? null : _error;

    internal void Configure(IEnumerable<string> selection, bool privacy)
    {
        var selected = selection.Where(AgentProviders.ValidId).Distinct().Take(100).ToHashSet(StringComparer.Ordinal);
        if (_private == privacy && _selection.SetEquals(selected)) return;
        _checked = default;
        _selection = selected;
        _private = privacy;
        if (!privacy && !_loaded) Load();
        var keep = _entries.Where(e => selected.Contains(e.Id)).ToArray();
        if (keep.Length != _entries.Length)
        {
            _entries = keep;
            _dirty = true;
        }
        if (!privacy && _dirty) Save(_since);
    }

    internal void Observe(PulseSnapshot snapshot)
    {
        if (_private || _selection.Count == 0 || snapshot.Checked <= _checked || snapshot.Error != null) return;
        _checked = snapshot.Checked.ToUniversalTime();
        var latest = new Dictionary<string,BriefingStamp>(StringComparer.Ordinal);
        foreach (var entry in _entries) latest.TryAdd(entry.Id,entry);
        bool flush = false;
        HashSet<BriefingStamp>? recorded = null;
        var additions = new HashSet<BriefingStamp>();
        void Add(AgentEntry row, bool recent)
        {
            if (!_selection.Contains(row.Id) || row.Updated is not { } at || at == default ||
                at > _checked || _checked - at > Lifetime) return;
            string? state = row.Status switch
            {
                "Idle" when row.Completed => "Completed",
                "Waiting" or "Active" or "Error" => row.Status,
                _ => null
            };
            if (state == null) return;
            latest.TryGetValue(row.Id,out var prior);
            if (!recent && prior != null && at < prior.At) return;
            var stamp = new BriefingStamp(row.Id,state,at.ToUniversalTime());
            if (stamp == prior || (recorded ??= _entries.ToHashSet()).Contains(stamp)) return;
            additions.Add(stamp);
        }
        foreach (var row in snapshot.Agents.Take(100)) Add(row,false);
        foreach (var row in snapshot.Recent.Take(512))
            if (row.Id.StartsWith("vscode:",StringComparison.Ordinal)) Add(row,true);

        if (additions.Count > 0 || (_entries.Length > 0 && _checked - _entries[^1].At > Lifetime))
        {
            // Keep the latest timestamp during a run of active heartbeats.
            // An intervening report or error starts a distinct run.
            var active = new HashSet<string>(StringComparer.Ordinal);
            var next = _entries.Concat(additions).Where(e => e.At <= _checked && _checked - e.At <= Lifetime)
                .OrderByDescending(e => e.At).ThenBy(e => e.Id,StringComparer.Ordinal)
                .ThenBy(e => e.State,StringComparer.Ordinal).Where(e =>
                {
                    if (e.State == "Active") return active.Add(e.Id);
                    active.Remove(e.Id);
                    return true;
                }).Take(Limit).ToArray();
            if (!_entries.SequenceEqual(next))
            {
                flush = next.Any(e => additions.Contains(e) && (e.State != "Active" ||
                    !latest.TryGetValue(e.Id,out var prior) || prior.State != "Active" || prior.At <= _since));
                _entries = next;
                _dirty = true;
            }
        }
        if (_dirty && (flush || _checked - _lastWrite >= HeartbeatInterval)) Save(_since);
    }

    internal bool Mark(DateTimeOffset through) => !_private && through != default && through <= _checked &&
        !(_since > through) && Save(through.ToUniversalTime());

    internal bool Reset() => !_private && Save(null);

    private void Load()
    {
        _loaded = true;
        if (folder == null) return;
        try
        {
            _original = Read(folder);
            if (_original == null) return;
            var data = JsonSerializer.Deserialize<Document>(_original,Format);
            if (data is not { Version: 1, Entries.Length: <= Limit } ||
                data.Since is { } since && (since == default || since.Offset != TimeSpan.Zero) ||
                data.Entries.Any(e => e == null || !AgentProviders.ValidId(e.Id) ||
                    e.State is not ("Active" or "Waiting" or "Error" or "Completed") ||
                    e.At == default || e.At.Offset != TimeSpan.Zero)) throw new InvalidDataException();
            var now = DateTimeOffset.UtcNow;
            _since = data.Since > now ? null : data.Since;
            _entries = data.Entries.Where(e => e.At <= now && now - e.At <= Lifetime)
                .Distinct().OrderByDescending(e => e.At).ToArray();
            _dirty = data.Since != _since || _entries.Length != data.Entries.Length;
        }
        catch (Exception ex) when (ActivityRules.Expected(ex))
        {
            _error = "Couldn’t load briefing.json. Check the file and restart Daybreak.";
        }
    }

    private static byte[]? Read(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return null;
            if (!WorkspaceTarget.AvailableFolder(root)) throw new InvalidDataException();
            string path = Path.Combine(root,FileName);
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidDataException();
            using var stream = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read | FileShare.Delete);
            if (stream.Length is < 1 or > 131072) throw new InvalidDataException();
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private bool Save(DateTimeOffset? since)
    {
        if (_private || _error != null) return false;
        if (!_dirty && _since == since) return true;
        try
        {
            if (folder != null)
            {
                if (!Directory.Exists(folder))
                {
                    // Check the nearest existing ancestor before creating any
                    // subdirectories, including a first-time profile.
                    var parent = new DirectoryInfo(folder).Parent;
                    while (parent != null && !parent.Exists) parent = parent.Parent;
                    if (parent == null || !WorkspaceTarget.AvailableFolder(parent.FullName))
                        throw new InvalidDataException();
                    Directory.CreateDirectory(folder);
                }
                if (!WorkspaceTarget.AvailableFolder(folder)) throw new InvalidDataException();
                string path = Path.Combine(folder,FileName);
                using var guard = new FileStream(path + ".lock",FileMode.CreateNew,FileAccess.Write,
                    FileShare.None,1,FileOptions.DeleteOnClose);
                if (!Read(folder).AsSpan().SequenceEqual(_original)) throw new IOException("History changed.");
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1,since,_entries),Format);
                string temp = Path.Combine(folder,Path.GetRandomFileName());
                bool created = false;
                try
                {
                    using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        created = true;
                        stream.Write(bytes);
                    }
                    if (_original == null) File.Move(temp,path);
                    else File.Replace(temp,path,null);
                    created = false;
                    _original = bytes;
                }
                finally { if (created) File.Delete(temp); }
            }
            _dirty = false;
            _lastWrite = _checked;
            _since = since;
            return true;
        }
        catch (Exception ex) when (ActivityRules.Expected(ex))
        {
            _error = "Couldn’t save briefing.json. The previous checkpoint is unchanged. Restart Daybreak to retry.";
            return false;
        }
    }
}
