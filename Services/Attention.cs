using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal sealed record AttentionItem(AgentEntry Agent, string Kind)
{
    internal string? QuestionKey { get; init; }
    internal Guid? PermissionId { get; init; }
    internal bool CanAnswer { get; init; }
    internal ReplyState Delivery { get; init; }
    internal bool CanAcknowledge => Kind == "Decision" && QuestionKey != null && CanAnswer &&
        Agent.CanOpen && Agent.Updated != null && Delivery == ReplyState.None;
    internal string Label => Kind switch
    {
        "Decision" when PermissionId!=null => "Live permission request",
        "Decision" when Delivery == ReplyState.Queued => "Answer queued",
        "Decision" when Delivery == ReplyState.Unconfirmed => "Check delivery",
        "Decision" when QuestionKey != null => "Unanswered question",
        "Decision" => Agent.Status == "Stale" ? "Check request" : "Needs a decision",
        "Error" => "Error",
        _ => "Ready to review"
    };
}

internal sealed record AttentionSnapshot(IReadOnlyList<AttentionItem> Items, DateTimeOffset Checked,
    string? Error, bool CanUndo, int Unavailable)
{
    internal int Decisions => Items.Count(a => a.Kind == "Decision");
    internal int Errors => Items.Count(a => a.Kind == "Error");
    internal int Reviews => Items.Count(a => a.Kind == "Review");
    internal string? RestoreQuestion { get; init; }
    internal static readonly AttentionSnapshot Empty = new([], DateTimeOffset.MinValue, null, false, 0);
}

// Open questions and the latest observation have independent lifetimes.
// A review refers to an error or report, never to a question or conversation.
internal sealed partial class AttentionInbox
{
    internal const string FileName = "attention.json";
    private const int Limit = 512;
    private sealed record Receipt(string Id, string Kind, DateTimeOffset At);
    private Receipt[] _seen = [];
    private Receipt[]? _undo;
    private readonly string? _folder;
    private readonly bool _readOnly;

    // With no folder the independent shell has a fresh, memory-only inbox.
    internal AttentionInbox(string? folder)
    {
        _folder = folder;
        if (folder == null) return;
        LoadAnswered();
        var path = Path.Combine(folder, FileName);
        if (!File.Exists(path)) return;
        try
        {
            var file = new FileInfo(path);
            if (file.Length > 256 * 1024 || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException();
            var rows = JsonSerializer.Deserialize<Receipt[]>(File.ReadAllBytes(path));
            if (rows == null || rows.Length > Limit || rows.Any(x => x == null ||
                !AgentProviders.ValidId(x.Id) || x.Kind is not ("Review" or "Error") || x.At == default))
                throw new InvalidDataException();
            _seen = rows;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            _readOnly = true; // Don't hide items or overwrite a damaged file.
        }
    }

    internal AttentionSnapshot Build(PulseSnapshot all, Profile profile)
    {
        if (profile.PulseThreads.Length == 0) return AttentionSnapshot.Empty;
        var selected = profile.PulseThreads.ToHashSet(StringComparer.Ordinal);
        var items = new List<AttentionItem>();
        int unavailable = 0;
        int latest = -1;
        bool incomplete = false;
        foreach (var agent in all.Agents)
        {
            if (!selected.Remove(agent.Id)) continue;
            incomplete |= agent.QuestionCheckIncomplete;
            foreach (var q in agent.Questions)
            {
                if (_answered.Count > 0 && _answered.TryGetValue(ReplyLedger.Fingerprint(agent.Id, q.Key, q.At), out int position))
                {
                    latest = Math.Max(latest, position);
                    continue;
                }
                var question = agent with
                {
                    Name = profile.PulsePrivate ? "" : agent.Name,
                    Summary = profile.PulsePrivate ? "" : q.Text,
                    Status = "Waiting", Updated = q.At, PendingInput = true, Completed = false, Questions = []
                };
                items.Add(new(question, "Decision")
                {
                    QuestionKey = q.Key, CanAnswer = q.Async && !profile.PulsePrivate && agent.CanOpen &&
                        !agent.QuestionCheckIncomplete && agent.Updated != null
                });
            }
            var kind = Classify(agent, all.Checked);
            if (kind == "Decision" && agent.QuestionSignal && agent.Questions.Count > 0) continue;
            if (kind == null)
            {
                if (agent.Status is "Unknown" or "Stale") unavailable++;
                continue;
            }
            if (kind != "Decision" && agent.Updated is { } at &&
                Array.Exists(_seen, r => r.Id == agent.Id && r.Kind == kind && r.At == at)) continue;
            // Redact at the UI boundary too, including tooltips and automation names.
            items.Add(new(profile.PulsePrivate ? agent with { Name = "", Summary = "", Questions = [] } :
                agent with { Questions = [] }, kind));
        }
        string? error = all.Error == null ? null : "Agent activity is unavailable. Check Agent Pulse.";
        if (incomplete) error = "Some questions are still being checked or couldn’t be saved. Check Codex for updates.";
        if (_readOnly) error = "Review history unavailable. Check attention.json in Daybreak’s local folder.";
        if (_answersReadOnly) error = "Local question history unavailable. Check answered-questions.json in Daybreak’s local folder.";
        if (all.Checked == DateTimeOffset.MinValue) error = "Checking agent activity…";
        var ordered = items.OrderBy(i => i.Kind == "Decision" ? 0 : i.Kind == "Error" ? 1 : 2)
            .ThenByDescending(i => i.Agent.Updated).ThenBy(i => i.Agent.Name).ToArray();
        return new(ordered, all.Checked, error, _undo != null && !profile.PulsePrivate, unavailable + selected.Count)
        {
            RestoreQuestion = latest < 0 || profile.PulsePrivate ? null : _answerOrder[latest]
        };
    }

    private static string? Classify(AgentEntry a, DateTimeOffset now)
    {
        if (a.Updated is not { } at || at - now > TimeSpan.FromMinutes(2)) return null;
        return a.Status switch
        {
            "Waiting" => "Decision",
            "Stale" when a.PendingInput => "Decision",
            "Error" => "Error",
            "Idle" when a.Completed && now - at <= TimeSpan.FromHours(24) => "Review",
            _ => null
        };
    }

    // Do not acknowledge another report if a refresh overtook the click.
    internal bool Mark(AttentionSnapshot current, AttentionItem item, bool privacy)
    {
        if (privacy || item.Kind is not ("Review" or "Error") || !current.Items.Contains(item) ||
            item.Agent.Updated is not { } at || !AgentProviders.ValidId(item.Agent.Id)) return false;
        var receipt = new Receipt(item.Agent.Id, item.Kind, at);
        var next = _seen.Where(r => r.Id != receipt.Id || r.Kind != receipt.Kind)
            .Append(receipt).TakeLast(Limit).ToArray();
        Write(next);
        _undo = _seen;
        _seen = next;
        return true;
    }

    internal void Undo(bool privacy)
    {
        if (privacy || _undo == null) return;
        Write(_undo);
        _seen = _undo;
        _undo = null;
    }

    private void Write(Receipt[] rows)
    {
        if (_folder == null) return;
        if (_readOnly) throw new InvalidDataException("Review history is read only.");
        Directory.CreateDirectory(_folder);
        string temporary = Path.Combine(_folder, Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(rows));
            File.Move(temporary, Path.Combine(_folder, FileName), true);
        }
        finally { File.Delete(temporary); }
    }
}
