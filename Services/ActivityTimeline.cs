using System;
using System.Collections.Generic;
using System.Linq;

namespace Daybreak;

// The session retains display data only. Rules never receive a command
// extracted from an update and a bookmark is just a bit on a local row.
internal sealed record ActivityEvent(long Number, string Id, string Name, string State, string Detail,
    DateTimeOffset At, bool Initial, bool Bookmarked, ActivityRuleMatch[] Suggestions)
{
    internal string Source => AgentProviders.Source(Id);
    internal bool NeedsInput => State is "Waiting" or "Question";
}

internal sealed class ActivityTimeline
{
    internal const int Limit = 400, BookmarkLimit = 100;
    internal ActivityRules Rules { get; }
    internal bool Private { get; private set; }
    internal PulseSnapshot Latest { get; private set; } = new([],default,null);
    internal int SelectionCount => _selection.Count;
    internal int EnabledRules => Rules.Paused || Private ? 0 : Rules.Rules.Count(rule => rule.Enabled);
    internal long Revision { get; private set; }
    private readonly HashSet<string> _selection = new(StringComparer.Ordinal);
    private readonly List<ActivityEvent> _rows = [];
    private readonly Dictionary<string,AgentEntry> _previous = new(StringComparer.Ordinal);
    private long _serial;
    internal IReadOnlyList<ActivityEvent> Events => _rows;
    internal ActivityTimeline(string? folder) => Rules = new ActivityRules(folder);

    internal bool Configure(IEnumerable<string> selection, bool privacy)
    {
        var ids = selection.Where(AgentProviders.ValidId).Distinct().Take(100).ToArray();
        if (_selection.SetEquals(ids) && Private == privacy) return false;
        Private = privacy;
        _selection.Clear();
        _selection.UnionWith(ids);
        _rows.RemoveAll(r => privacy || !_selection.Contains(r.Id));
        _previous.Clear();
        Latest = new([],default,null);
        Rules.Reset();
        Revision++;
        return true;
    }

    internal static string State(AgentEntry row) => row.Status == "Idle" && row.Completed ? "Completed" : row.Status;

    internal bool Bookmark(long number)
    {
        int index = _rows.FindIndex(r => r.Number == number);
        if (Private || index < 0) return false;
        var row = _rows[index];
        if (!row.Bookmarked && _rows.Count(r => r.Bookmarked) >= BookmarkLimit) return false;
        _rows[index] = row with { Bookmarked = !row.Bookmarked };
        Revision++;
        return true;
    }

    internal bool CanOffer(long number, ActivityRuleMatch match) =>
        !Private && match.Action is "performance" or "controls" or "tasks" or "daybreak-files" &&
        _selection.Contains(match.AgentId) && Rules.IsCurrent(match) &&
        _rows.Any(r => r.Number == number && r.Id == match.AgentId && r.Suggestions.Contains(match));

    internal void ClearUnmarked()
    {
        _rows.RemoveAll(r => !r.Bookmarked);
        Revision++;
    }

    // A VS Code build can start and finish between two polls. Reconstruct
    // those transitions in order without replaying activity from before the
    // baseline, exposing unselected IDs, or disturbing other agents' state.
    internal IReadOnlyList<ActivityRuleMatch> Observe(PulseSnapshot snapshot)
    {
        if (snapshot.Checked <= Latest.Checked || _selection.Count == 0) return [];
        var selected = snapshot.Agents.Where(r => _selection.Contains(r.Id)).DistinctBy(r => r.Id).ToArray();
        if (Private)
        {
            Latest = new(selected.Select(a => new AgentEntry(a.Id,"",a.Status,"",a.Updated)
                { Completed = a.Completed, PendingInput = a.PendingInput }).ToArray(),snapshot.Checked,
                snapshot.Error == null ? null : "Activity unavailable.");
            return [];
        }

        var notices = new List<ActivityRuleMatch>();
        if (Latest.Checked != default && snapshot.Recent.Count > 0)
        {
            var prior = Latest.Agents.ToDictionary(a => a.Id,StringComparer.Ordinal);
            var updates = snapshot.Recent.Where(e => e.Id.StartsWith("vscode:",StringComparison.Ordinal) &&
                prior.ContainsKey(e.Id) && e.Updated > Latest.Checked && e.Updated < snapshot.Checked)
                .OrderBy(e => e.Updated).TakeLast(128).GroupBy(e => e.Updated!.Value);
            foreach (var batch in updates)
            {
                foreach (var item in batch) prior[item.Id] = item;
                Frame(new(prior.Values.ToArray(), batch.Key, null), notices);
            }
        }
        Latest = new(selected,snapshot.Checked,snapshot.Error);
        Frame(Latest,notices);
        return notices;
    }

    private void Frame(PulseSnapshot pulse, List<ActivityRuleMatch> notices)
    {
        var matches = Rules.Evaluate(pulse,false);
        notices.AddRange(matches.Where(m => m.Action != "bookmark"));
        foreach (var row in pulse.Agents)
        {
            bool initial = !_previous.TryGetValue(row.Id, out var last);
            if (last?.Updated != null && row.Updated < last.Updated) continue;
            bool editor = row.Id.StartsWith("vscode:",StringComparison.Ordinal);
            bool changed = initial || State(last!) != State(row) ||
                (row.Updated != last!.Updated && (row.Completed || editor)) ||
                (!editor && (row.Summary != last.Summary || row.Name != last.Name));
            var rules = matches.Where(m => m.AgentId == row.Id).ToArray();
            if (changed || rules.Any(m => m.Trigger != "Question"))
                Add(row, State(row), row.Summary, row.Updated ?? pulse.Checked, initial,
                    rules.Where(m => m.Trigger != "Question"));
            if (!row.QuestionCheckIncomplete && row.CanOpen && row.Questions.Count != 0)
            {
                var keys = last?.Questions.Select(q => q.Key).ToHashSet(StringComparer.Ordinal);
                foreach (var q in row.Questions.Take(100))
                    if (keys?.Contains(q.Key) != true)
                        Add(row, "Question", q.Text, q.At, initial, rules.Where(m => m.Trigger == "Question" && m.At == q.At));
            }
            _previous[row.Id] = row;
        }
    }

    private void Add(AgentEntry row, string state, string text, DateTimeOffset at, bool initial,
        IEnumerable<ActivityRuleMatch> matched)
    {
        var rules = matched.ToArray();
        bool bookmark = rules.Any(m => m.Action == "bookmark") && _rows.Count(e => e.Bookmarked) < BookmarkLimit;
        var suggestions = rules.Where(m => m.Action is not (null or "bookmark")).DistinctBy(m => m.Action).ToArray();
        var entry = new ActivityEvent(++_serial, row.Id, TurnSample.Clean(row.Name,160), state,
            TurnSample.Clean(text,640), at, initial, bookmark, suggestions);
        int before = _rows.FindIndex(r => r.At <= at);
        if (before < 0) _rows.Add(entry); else _rows.Insert(before,entry);
        if (_rows.Count > Limit) _rows.RemoveAt(_rows.FindLastIndex(r => !r.Bookmarked));
        Revision++;
    }

    internal IEnumerable<ActivityEvent> Filter(string source, string view, string query)
    {
        string term = query.Trim();
        return _rows.Where(r => (source == "All" || source == r.Source) && (view switch
        {
            "Needs input" => r.NeedsInput,
            "Issues" => r.State is "Error" or "Stale",
            "Completed" => r.State == "Completed",
            "Saved" => r.Bookmarked,
            "Suggested" => r.Suggestions.Any(m => CanOffer(r.Number,m)),
            _ => true
        }) && (term.Length == 0 || r.Name.Contains(term,StringComparison.OrdinalIgnoreCase) ||
            r.Detail.Contains(term,StringComparison.OrdinalIgnoreCase) || r.Source.Contains(term,StringComparison.OrdinalIgnoreCase)));
    }
}
