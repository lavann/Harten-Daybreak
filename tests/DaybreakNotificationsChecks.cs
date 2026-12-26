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
        Observe(question with { QuestionKey = "secret-key-3" });
        Observe(question with { QuestionKey = "secret-key-4" });
        Observe(question with { QuestionKey = "secret-key-5", Delivery = ReplyState.Queued });
        expect(feed.Unread == 2 && banners.Count == 3, "two different questions survive identical counts and queued answers stay quiet");
        profile = profile with { PulseThreads = profile.PulseThreads.Reverse().ToArray() };
        feed.Quiet = true;
        Observe(review with { Agent = review.Agent with { Updated = Start.AddMinutes(5) } });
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
