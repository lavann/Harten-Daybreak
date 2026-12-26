using System;
using System.Collections.Generic;
using System.Linq;

namespace Daybreak;

internal static class DaybreakNotificationsChecks
{
    private static readonly DateTimeOffset Start = new(2030, 4, 8, 10, 0, 0, TimeSpan.Zero);

    internal static void Run(Action<bool, string> expect)
    {
        var now = Start;
        var feed = new DaybreakNotifications(() => now);
        int changes = 0;
        var banners = new List<DaybreakNotice>();
        feed.Changed += () => changes++;
        feed.Banner += banners.Add;

        expect(feed.Items.Count == 0 && feed.Unread == 0 && !feed.Quiet, "start with an empty local feed");
        feed.Post("one", "First", "Example", "controls");
        long first = feed.Items.Single().Id;
        feed.Post("two", "Second", "Example");
        feed.Post("one", "First", "Repeated");
        expect(feed.Items.Select(n => n.Key).SequenceEqual(["two", "one"]) && feed.Unread == 2 &&
            banners.Count == 2 && changes == 2 && banners.First().Created == Start,
            "newest first with one banner per event and no rapid repeats across interleaved keys");
        feed.MarkRead(first);
        feed.MarkRead(first);
        feed.MarkRead(-1);
        expect(feed.Items.Last().Read && feed.Unread == 1 && changes == 3, "read by stable ID once");
        feed.MarkAllRead();
        feed.MarkAllRead();
        feed.Dismiss(first);
        feed.Dismiss(first);
        expect(feed.Items.Count == 1 && feed.Unread == 0 && changes == 5 && banners.Count == 2,
            "acknowledging or dismissing does not raise banners or affect other items");
        now = now.AddSeconds(4);
        feed.Post("one", "First", "Repeated");
        expect(feed.Items.Count == 1, "immediate duplicate remains suppressed even after dismissal");
        feed.Quiet = true;
        feed.Quiet = true;
        now = now.AddSeconds(1);
        feed.Post("one", "First", "Next occurrence");
        feed.Quiet = false;
        expect(feed.Items.Count == 2 && feed.Unread == 1 && feed.Items[0].Id > first &&
            banners.Count == 2 && changes == 8, "quiet mode retains unread history without replay on resume");
        feed.Clear();
        feed.Clear();
        expect(feed.Items.Count == 0 && feed.Unread == 0 && changes == 9, "clear is idempotent");
        for (int i = 0; i <= DaybreakNotifications.Limit; i++) feed.Post($"event-{i}", "Example", "Local");
        expect(feed.Items.Count == DaybreakNotifications.Limit && feed.Unread == DaybreakNotifications.Limit &&
            feed.Items.Last().Key == "event-1" && feed.Items.Select(n => n.Id).Distinct().Count() == feed.Items.Count,
            "discard the oldest entries at capacity and never reuse IDs");
        CheckAttention(expect);
        CheckCurrentAlerts(expect);
        CheckSystem(expect);
    }

    private static void CheckAttention(Action<bool, string> expect)
    {
        var feed = new DaybreakNotifications(() => Start);
        var banners = new List<DaybreakNotice>();
        feed.Banner += banners.Add;
        var agent = new AgentEntry("local:secret-agent", "Secret name", "Waiting", "Secret question", Start);
        var profile = new Profile { PulseThreads = [agent.Id, "local:secret-other"] };
        var decision = new AttentionItem(agent, "Decision") { QuestionKey = "secret-key" };
        var review = new AttentionItem(agent with { Status = "Idle", Completed = true }, "Review");
        var error = new AttentionItem(agent with { Status = "Error" }, "Error");
        int tick = 0;
        AttentionSnapshot Snapshot(params AttentionItem[] rows) => new(rows, Start.AddSeconds(++tick), null, false, 0);
        void Observe(params AttentionItem[] rows) => feed.Observe(Snapshot(rows), profile);

        feed.Observe(AttentionSnapshot.Empty, profile);
        feed.Observe(Snapshot() with { Error = "Secret provider error" }, profile);
        Observe(decision);
        Observe(decision with { Agent = agent with { Updated = Start.AddHours(1) } });
        expect(feed.Items.Count == 0, "startup placeholders and initial pending questions never generate alerts");
        var question = decision with { QuestionKey = "secret-key-2" };
        Observe(decision, question, question, review, error, error,
            new(agent with { Id = "local:unselected" }, "Error"));
        var grouped = feed.Items.Single();
        expect(grouped.Action == "attention" && grouped.Message == "1 decision · 1 error · 1 review" &&
            !grouped.ToString().Contains("secret", StringComparison.OrdinalIgnoreCase) && banners.Single() == grouped,
            "group distinct selected events without thread names, text, IDs or question keys");
        Observe();
        Observe(decision, question, review, error);
        feed.Clear();
        Observe(review, error);
        expect(feed.Items.Count == 0 && banners.Count == 1, "missed scans, review undo and clear never replay events");
        var first = question with { QuestionKey = "secret-key-3" };
        var second = question with { QuestionKey = "secret-key-4" };
        Observe(first);
        Observe(first, second);
        Observe(first, second, question with { QuestionKey = "secret-key-5", Delivery = ReplyState.Queued });
        expect(feed.Unread == 2 && banners.Count == 3, "two different questions survive identical counts and queued answers stay quiet");
        profile = profile with { PulseThreads = profile.PulseThreads.Reverse().ToArray() };
        feed.Quiet = true;
        Observe(first, second, review with { Agent = review.Agent with { Updated = Start.AddMinutes(5) } });
        expect(feed.Unread == 3 && banners.Count == 3, "reordering the agent set keeps history and counts a later report");
        feed.Quiet = false;
        feed.Post("system", "Example", "Local status", "controls");
        profile = profile with { PulsePrivate = true };
        Observe(decision);
        Observe(review);
        expect(feed.Items is [{ Key: "system" }] && banners.Count == 4, "privacy purges and suppresses only attention alerts");
        profile = profile with { PulsePrivate = false };
        Observe(review);
        expect(feed.Items.Count == 1, "leaving private display starts with a silent baseline");
        Observe(error);
        expect(feed.Items.Count == 2, "alerts resume after private display");
        profile = profile with { PulseThreads = [agent.Id] };
        Observe(decision);
        expect(feed.Items is [{ Key: "system" }], "changing selected agents clears old attention records and starts silently");
    }

    private static void CheckCurrentAlerts(Action<bool, string> expect)
    {
        var now = Start;
        var profile = new Profile { PulseThreads = ["local:first", "local:second"] };
        var agent = new AgentEntry("local:first", "Private name", "Idle", "Private text", now) { Completed = true };
        var feed = new DaybreakNotifications(() => now);
        int banners = 0, changes = 0;
        feed.Banner += _ => banners++;
        feed.Changed += () => changes++;
        void Observe(params AttentionItem[] pending) => feed.Observe(new(pending, now, null, false, 0), profile);
        Observe();
        var report = new AttentionItem(agent, "Review");
        foreach (int minute in new[] { 40, 47, 48 })
        {
            now = Start.AddMinutes(minute);
            report = report with { Agent = agent with { Updated = now } };
            Observe(report);
        }
        expect(feed.Unread == 1 && feed.Items is [{ Message: "1 review" }] && feed.Items[0].Created == now,
            "three successive reports for one thread leave one current review alert");
        var latest = feed.Items.Single();
        Observe(report);
        feed.Observe(new([], now.AddMinutes(-1), null, false, 0), profile);
        feed.Observe(new([], now, "Check failed", false, 0), profile);
        expect(feed.Items.Single() == latest && changes == 3 && banners == 3,
            "unchanged, stale and failed observations leave the current alert alone");
        var error = new AttentionItem(agent with { Id = "local:second", Status = "Error" }, "Error");
        Observe(report, error);
        expect(feed.Unread == 2 && feed.Items is [{ Message: "1 error · 1 review" }],
            "the tray groups live updates and counts each outstanding alert once");
        Observe(error);
        expect(feed.Unread == 1 && feed.Items is [{ Message: "1 error" }] && banners == 4,
            "reviewing an item at the same check time silently updates the remaining counts");
        Observe(error, report);
        expect(feed.Unread == 1 && banners == 4, "undo does not replay a reviewed notification");
        Observe();
        expect(feed.Items.Count == 0 && feed.Unread == 0, "no stale alerts after the final item resolves");

        var first = new AttentionItem(agent, "Decision") { QuestionKey = "one" };
        var second = first with { QuestionKey = "two" };
        var other = error with { Agent = error.Agent with { Updated = now.AddSeconds(1) } };
        Observe(first, second, other);
        var lost = new PulseSnapshot([agent with { Status = "Unknown" }, other.Agent], now, null);
        feed.Observe(new([other], now, null, false, 1), profile, lost);
        expect(feed.Unread == 3 && feed.Items is [{ Message: "2 decisions · 1 error" }],
            "an inaccessible source doesn't silently drop its unanswered questions");
        Observe(first with { Delivery = ReplyState.Queued }, second, other);
        expect(feed.Unread == 2 && feed.Items is [{ Message: "1 decision · 1 error" }],
            "queuing a reply retires only the matching question alert");
        feed.Post("files", "Example", "File copied");
        feed.MarkAttentionRead();
        Observe(second, other);
        expect(feed.Unread == 1 && !feed.Items[0].Read && feed.Items[1].Read,
            "opening the inbox reads only its notification and refreshes do not rearm it");
        var third = first with { QuestionKey = "three" };
        Observe(second, third, other);
        expect(feed.Unread == 2 && feed.Items is [{ Message: "1 decision" }, { Key: "files" }],
            "a fresh alert cannot resurrect read entries");
        feed.Dismiss(feed.Items[0].Id);
        Observe(second, third, other);
        expect(feed.Items is [{ Key: "files" }], "dismissed attention remains dismissed on the next refresh");
        for (int i = 0; i < 2; i++)
        {
            var next = third with { QuestionKey = $"new-{i}" };
            Observe(next);
            expect(feed.Unread == 2 && feed.Items.Count == 2, "fresh alert alongside unrelated history");
            feed.MarkAllRead();
            Observe(next);
            expect(feed.Unread == 0, "mark all read survives refresh");
            feed.Clear();
            Observe(next);
            expect(feed.Items.Count == 0, "cleared alerts stay cleared");
            feed.Post($"copied-{i}", "Example", "File copied");
        }
    }

    private static void CheckSystem(Action<bool, string> expect)
    {
        var feed = new DaybreakNotifications(() => Start);
        int banners = 0;
        feed.Banner += _ => banners++;
        feed.ObserveSystem(null, null, null);
        feed.ObserveSystem(false, 10, false);
        feed.ObserveSystem(false, 9, false);
        expect(feed.Items.Count == 0, "initial offline and low battery samples are quiet");
        feed.ObserveSystem(true, 15, true);
        feed.ObserveSystem(null, -1, false);
        feed.ObserveSystem(false, 20, false);
        expect(feed.Items.Count == 3 && banners == 3 && feed.Items.All(n => n.Action == "controls") &&
            feed.Items[0].Key == "battery" && feed.Items[1].Title == "Network offline" && feed.Items[2].Title == "Network restored",
            "alert on real network changes and unplugging at low charge");
        feed.ObserveSystem(false, 21, false);
        feed.ObserveSystem(null, 101, false);
        feed.ObserveSystem(false, 19, false);
        feed.ObserveSystem(false, 25, false);
        feed.ObserveSystem(false, 18, false);
        expect(feed.Unread == 3, "unknown samples and battery fluctuations cannot repeat low charge warnings");
        feed.Quiet = true;
        feed.ObserveSystem(true, 26, false);
        feed.ObserveSystem(true, 12, false);
        feed.Quiet = false;
        expect(feed.Unread == 5 && banners == 3, "system events rearm after charge recovery and honour quiet mode");
        feed.Clear();
        feed.ObserveSystem(true, 11, false);
        expect(feed.Items.Count == 0, "clearing notification history does not reset system observations");
    }
}
