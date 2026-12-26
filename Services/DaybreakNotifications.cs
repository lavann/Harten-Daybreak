using System;
using System.Collections.Generic;
using System.Linq;

namespace Daybreak;

internal sealed record DaybreakNotice(long Id, string Key, string Title, string Message,
    string? Action, DateTimeOffset Created, bool Read);

// Session-only feed owned by the UI thread. No timers, system subscriptions,
// persistent receipts or provider calls. The host supplies local observations.
internal sealed class DaybreakNotifications
{
    internal const int Limit = 50;
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(5);
    private readonly Func<DateTimeOffset> _clock;
    private readonly List<DaybreakNotice> _items = [];
    private readonly Queue<(string Key, DateTimeOffset At)> _recent = [];
    private long _nextId;
    private bool _quiet;
    private bool? _online, _low;

    // Only identities take part in comparison. Never retain an AttentionItem,
    // thread title, question text, provider message or reply in the feed.
    private readonly record struct EventId(string Agent, string Kind, string? Question, long Stamp);
    private HashSet<EventId> _seen = [];
    private HashSet<string> _scope = new(StringComparer.Ordinal);
    private bool _private, _primed;
    private DateTimeOffset _checked;

    internal DaybreakNotifications() : this(() => DateTimeOffset.Now) { }

    internal DaybreakNotifications(Func<DateTimeOffset> clock)
    {
        _clock = clock;
        Items = _items.AsReadOnly();
    }

    internal IReadOnlyList<DaybreakNotice> Items { get; }
    internal int Unread => _items.Count(n => !n.Read);
    internal event Action? Changed;
    internal event Action<DaybreakNotice>? Banner;

    internal bool Quiet
    {
        get => _quiet;
        set
        {
            if (_quiet == value) return;
            _quiet = value;
            Changed?.Invoke();
        }
    }

    // Local callers supply short, stable event keys, independent of display text.
    internal void Post(string key, string title, string message, string? action = null)
    {
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(title)) return;
        var now = _clock();
        while (_recent.TryPeek(out var first) && (now < first.At || now - first.At >= RepeatWindow))
            _recent.Dequeue();
        if (_recent.Any(r => r.Key == key)) return;
        if (_recent.Count == Limit) _recent.Dequeue();
        _recent.Enqueue((key, now));
        Add(key, title, message, action, now);
    }

    private void Add(string key, string title, string message, string? action, DateTimeOffset now)
    {
        var notice = new DaybreakNotice(++_nextId, key, title, message, action, now, false);
        if (_items.Count == Limit) _items.RemoveAt(Limit - 1);
        _items.Insert(0, notice);
        Changed?.Invoke();
        if (!Quiet && _items.Contains(notice)) Banner?.Invoke(notice);
    }

    internal void MarkRead(long id)
    {
        int index = _items.FindIndex(n => n.Id == id && !n.Read);
        if (index < 0) return;
        _items[index] = _items[index] with { Read = true };
        Changed?.Invoke();
    }

    internal void MarkAllRead()
    {
        if (Unread == 0) return;
        for (int i = 0; i < _items.Count; i++)
            if (!_items[i].Read) _items[i] = _items[i] with { Read = true };
        Changed?.Invoke();
    }

    internal void Dismiss(long id)
    {
        if (_items.RemoveAll(n => n.Id == id) > 0) Changed?.Invoke();
    }

    internal void Clear()
    {
        // Keep baselines so clearing the feed does not replay outstanding work.
        if (_items.Count == 0) return;
        _items.Clear();
        Changed?.Invoke();
    }

    internal void Observe(AttentionSnapshot data, Profile profile)
    {
        if (_private != profile.PulsePrivate || !_scope.SetEquals(profile.PulseThreads))
        {
            _private = profile.PulsePrivate;
            _scope = profile.PulseThreads.ToHashSet(StringComparer.Ordinal);
            _seen.Clear();
            _checked = default;
            _primed = false;
            if (_items.RemoveAll(n => n.Action == "attention") > 0) Changed?.Invoke();
        }
        if (_private || _scope.Count == 0 || data.Checked == default || data.Checked < _checked ||
            (data.Error != null && data.Items.Count == 0)) return;

        // Cover 512 pending questions plus 100 selected threads. Keep recent
        // identities across missed scans, review/undo, and inbox refreshes.
        const int capacity = 1024;
        var current = new HashSet<EventId>();
        int decisions = 0, errors = 0, reviews = 0;
        foreach (var item in data.Items)
        {
            if (current.Count == capacity) break;
            if (!_scope.Contains(item.Agent.Id) || item.Kind is not ("Decision" or "Error" or "Review")) continue;
            var id = new EventId(item.Agent.Id, item.Kind, item.QuestionKey,
                item.QuestionKey == null ? item.Agent.Updated?.UtcTicks ?? 0 : 0);
            if (!current.Add(id) || !_primed || _seen.Contains(id) || item.Delivery == ReplyState.Queued) continue;
            switch (item.Kind)
            {
                case "Decision": decisions++; break;
                case "Error": errors++; break;
                case "Review": reviews++; break;
            }
        }
        foreach (var id in _seen)
        {
            if (current.Count == capacity) break;
            current.Add(id);
        }
        _seen = current;
        _primed = true;
        _checked = data.Checked;
        if (decisions + errors + reviews == 0) return;

        var parts = new List<string>(3);
        if (decisions > 0) parts.Add(decisions == 1 ? "1 decision" : $"{decisions} decisions");
        if (errors > 0) parts.Add(errors == 1 ? "1 error" : $"{errors} errors");
        if (reviews > 0) parts.Add(reviews == 1 ? "1 review" : $"{reviews} reviews");
        // Distinct question IDs may legitimately produce identical counts a
        // second apart. Identity comparison above is the duplicate check.
        Add("attention", "New in My Attention", string.Join(" · ", parts), "attention", _clock());
    }

    internal void ObserveSystem(bool? online, int? batteryPercent, bool? pluggedIn)
    {
        // Unknown samples neither announce a transition nor erase the last
        // reliable value. The first valid sample for each signal is silent.
        if (online is bool connected)
        {
            bool changed = _online.HasValue && _online != connected;
            _online = connected;
            if (changed) Add("network", connected ? "Network restored" : "Network offline",
                connected ? "A network connection is available." : "No network connection detected.",
                "controls", _clock());
        }
        if (batteryPercent is not (>= 0 and <= 100) || pluggedIn == null) return;
        bool low = !pluggedIn.Value && batteryPercent <= (_low == true ? 25 : 20);
        bool warn = _low == false && low;
        _low = low;
        if (warn) Add("battery", "Low battery", $"{batteryPercent}% remaining. Connect power.", "controls", _clock());
    }
}
