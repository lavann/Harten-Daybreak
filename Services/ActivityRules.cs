using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Daybreak;

internal sealed record ActivityRule(string Id, string Source, string Trigger, string? Action, bool Enabled)
{
    internal static ActivityRule Create(string source, string trigger, string? action) =>
        new(Guid.NewGuid().ToString("N"), source, trigger, action, true);

    internal bool Valid => Guid.TryParseExact(Id, "N", out var id) && id != Guid.Empty && Id == id.ToString("N") &&
        (Source is "*" or "codex" or "claude" or "vscode" or "local" || AgentProviders.ValidId(Source)) &&
        Trigger is "Waiting" or "Question" or "Completed" or "Error" or "Active" or "Stale" &&
        Action is null or "bookmark" or "controls" or "tasks" or "performance" or "daybreak-files";

    internal bool Includes(string agentId) =>
        Source == "*" || Source == agentId || Source == ActivityRules.Provider(agentId);
}

internal sealed record ActivityRuleMatch(string RuleId, string AgentId, string Trigger, DateTimeOffset At,
    string Title, string Message, string? Action)
{
    internal object? Session { get; init; }
    internal ActivityRule? Rule { get; init; }
}

// The only inputs are selected Pulse observations. No rule runs on a timer,
// executes text or reads provider files. The host owns notifications and UI.
internal sealed class ActivityRules
{
    internal const string FileName = "activity-rules.json";
    internal const int Limit = 24;
    private readonly string? _folder;
    private byte[]? _original;
    private sealed record Document(int Version, bool Paused, ActivityRule[] Rules);
    private static readonly JsonSerializerOptions Format = new()
    {
        MaxDepth = 4, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };
    internal IReadOnlyList<ActivityRule> Rules { get; private set; } = [];
    internal bool Paused { get; private set; }
    internal string? Error { get; }
    private sealed record Observation(string Status, DateTimeOffset Updated, HashSet<string> States,
        DateTimeOffset? QuestionTime, HashSet<string> Questions);
    private Dictionary<string,Observation> _previous = [];
    private DateTimeOffset _checked;
    private object _session = new();

    internal ActivityRules(string? folder)
    {
        _folder = folder;
        if (folder == null) return;
        try
        {
            _original = Read(folder);
            if (_original == null) return;
            var data = JsonSerializer.Deserialize<Document>(_original, Format);
            if (data is not { Version: 1 } || !Valid(data.Rules)) throw new InvalidDataException();
            Paused = data.Paused;
            Rules = Array.AsReadOnly(data.Rules);
        }
        catch (Exception ex) when (Expected(ex))
        {
            Error = "Couldn’t load activity-rules.json. Check the file and restart Daybreak.";
        }
    }

    internal static string Provider(string id)
    {
        int i = id.IndexOf(':');
        return i >= 0 ? id[..i] : "codex";
    }
    internal static string ProviderLabel(string key) => key switch
    {
        "*" => "All selected agents", "codex" => "Codex", "claude" => "Claude Code",
        "vscode" => "VS Code", "local" => "Local feed", _ => "Agent"
    };
    internal static string TriggerLabel(string trigger) => trigger switch
    {
        "Waiting" => "Needs input", "Question" => "New question", "Error" => "Error",
        "Completed" => "Work completed", "Stale" => "Updates stopped", "Active" => "Work started", _ => ""
    };
    internal static string ActionLabel(string? action) => action switch
    {
        null => "Notify me", "bookmark" => "Bookmark in Activity", "controls" => "Open Control Centre",
        "tasks" => "Open Task Manager", "performance" => "Open Performance", "daybreak-files" => "Open Daybreak Files", _ => ""
    };

    internal static string Describe(string? action) => action switch
    {
        null => "Daybreak adds a notification.",
        "bookmark" => "Daybreak bookmarks the event in Activity for this session.",
        _ => "Daybreak adds a notification. Choose “" + ActionLabel(action) + "” to open the tool."
    };

    internal void Reset()
    {
        _previous.Clear();
        _checked = default;
        _session = new();
    }

    internal bool IsCurrent(ActivityRuleMatch match) => !Paused && ReferenceEquals(match.Session, _session) &&
        match.Rule is { Enabled: true } rule && Rules.Any(r => ReferenceEquals(rule,r)) &&
        rule.Id == match.RuleId && rule.Action == match.Action && rule.Trigger == match.Trigger &&
        _previous.ContainsKey(match.AgentId) && rule.Includes(match.AgentId);

    internal IReadOnlyList<ActivityRuleMatch> Evaluate(PulseSnapshot snapshot, bool privacy)
    {
        if (privacy || Paused || Error != null || !Rules.Any(r => r.Enabled))
        {
            if (_previous.Count != 0 || _checked != default) Reset();
            return [];
        }
        if (snapshot.Checked <= _checked) return [];
        _checked = snapshot.Checked;
        var next = new Dictionary<string,Observation>();
        var matches = new List<ActivityRuleMatch>();
        foreach (var row in snapshot.Agents.Take(100))
        {
            if (!AgentProviders.ValidId(row.Id) || next.ContainsKey(row.Id) ||
                row.Updated is not { } time || time == default || time - _checked > TimeSpan.FromMinutes(2) ||
                row.Status is not ("Active" or "Waiting" or "Stale" or "Error" or "Idle")) continue;
            _previous.TryGetValue(row.Id, out var prior);
            if (prior != null && time < prior.Updated) { next[row.Id] = prior; continue; }

            string status = row.Status == "Idle" && row.Completed && _checked - time <= TimeSpan.FromHours(24)
                ? "Completed" : row.Status;
            // Record each status at most once for the same provider timestamp.
            // Ageing from Active to Stale legitimately keeps that timestamp.
            var states = prior != null && prior.Updated == time ? prior.States : new HashSet<string>();
            bool changed = states.Add(status) && prior != null &&
                (prior.Status != status || status == "Completed" && time > prior.Updated);
            // A question can arrive while work continues. Keep only opaque
            // identities for the latest batch, even after it disappears.
            var keys = prior?.Questions ?? [];
            DateTimeOffset? latest = row.QuestionCheckIncomplete ? null : prior?.QuestionTime ?? default(DateTimeOffset);
            HashSet<DateTimeOffset>? batches = null;
            if (latest != null && row.CanOpen)
                foreach (var q in row.Questions.Take(100).OrderBy(q => q.At))
                {
                    if (q.Key.Length is 0 or > 200 || q.At == default || q.At < latest ||
                        q.At - _checked > TimeSpan.FromMinutes(2)) continue;
                    if (q.At > latest) { latest = q.At; keys.Clear(); }
                    if (keys.Count < 512 && keys.Add(q.Key) && prior?.QuestionTime != null)
                        (batches ??= []).Add(q.At);
                }
            next[row.Id] = new(status,time,states,latest,keys);
            if (prior == null) continue; // Baseline on startup, re-selection and source recovery.

            if (!changed && batches == null) continue;
            foreach (var rule in Rules)
            {
                if (!rule.Enabled || !rule.Includes(row.Id)) continue;
                if (rule.Trigger == "Question" && batches != null)
                    foreach (var at in batches) Add(at);
                else if (changed && rule.Trigger == status) Add(time);
                void Add(DateTimeOffset at) => matches.Add(new(rule.Id, row.Id, rule.Trigger, at.ToUniversalTime(),
                    ProviderLabel(Provider(row.Id)) + " · " + TriggerLabel(rule.Trigger),
                    rule.Action switch
                    {
                        null => "View the update in Activity.", "bookmark" => "Saved in Activity for this session.",
                        _ => "Suggested action · " + ActionLabel(rule.Action)
                    }, rule.Action) { Session = _session, Rule = rule });
            }
        }
        _previous = next;
        return matches;
    }

    internal void Put(ActivityRule rule)
    {
        if (!rule.Valid) throw new InvalidDataException();
        var next = Rules.ToList();
        int index = next.FindIndex(r => r.Id == rule.Id);
        if (index < 0) next.Add(rule);
        else next[index] = rule;
        Save(next.ToArray(), Paused);
    }
    internal void Remove(string id) => Save(Rules.Where(r => r.Id != id).ToArray(), Paused);
    internal void SetPaused(bool paused)
    {
        if (paused == Paused) return;
        Save(Rules.ToArray(), paused);
        Reset();
    }

    private static bool Valid(ActivityRule[]? rules) => rules is { Length: <= Limit } &&
        rules.All(r => r is { Valid: true }) && rules.DistinctBy(r => r.Id).Count() == rules.Length &&
        rules.DistinctBy(r => (r.Source,r.Trigger,r.Action)).Count() == rules.Length;

    internal static bool Expected(Exception ex) => ex is IOException or InvalidDataException or JsonException or
        ArgumentException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or
        System.Security.SecurityException;

    private static byte[]? Read(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return null;
            if (!WorkspaceTarget.AvailableFolder(folder)) throw new InvalidDataException();
            string path = Path.Combine(folder,FileName);
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidDataException();
            using var stream = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read | FileShare.Delete);
            if (stream.Length is < 1 or > 32768) throw new InvalidDataException();
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private void Save(ActivityRule[] next, bool paused)
    {
        if (Error != null || !Valid(next)) throw new InvalidDataException();
        if (_folder != null)
        {
            Directory.CreateDirectory(_folder);
            if (!WorkspaceTarget.AvailableFolder(_folder)) throw new InvalidDataException();
            string path = Path.Combine(_folder,FileName);
            using var guard = new FileStream(path + ".lock", FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose);
            if (!Read(_folder).AsSpan().SequenceEqual(_original)) throw new IOException("Settings changed.");
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1,paused,next),Format);
            string temp = Path.Combine(_folder,Path.GetRandomFileName());
            bool created = false;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    stream.Write(bytes);
                    stream.Flush(true);
                }
                if (_original == null) File.Move(temp,path);
                else File.Replace(temp,path,null);
                created = false;
                _original = bytes;
            }
            finally { if (created) File.Delete(temp); }
        }
        Rules = Array.AsReadOnly(next);
        Paused = paused;
        if (!next.Any(r => r.Enabled)) Reset();
    }
}
