using System;
using System.Linq;

namespace Daybreak;

// Only synthetic, in-memory observations. No user account, clock or file access.
internal static class DailyBriefingChecks
{
    private static readonly DateTimeOffset Now = new(2026, 3, 29, 7, 0, 0, TimeSpan.Zero);
    private const string Design = "10000000-0000-4000-8000-000000000001";
    private const string Editor = "vscode:sample";

    internal static void Run(Action<bool, string> expect)
    {
        Ranges(expect);
        Outstanding(expect);
        Progress(expect);
        Boundaries(expect);
    }

    private static void Ranges(Action<bool, string> expect)
    {
        DateTimeOffset Start(BriefingRange range, DateTimeOffset? checkpoint = null) =>
            DailyBriefing.Start(range, Now, checkpoint, TimeZoneInfo.Utc);
        expect(Start(BriefingRange.Since) == Now.AddDays(-1) &&
            Start(BriefingRange.Since, Now.AddMinutes(1)) == Now.AddDays(-1),
            "a missing or future checkpoint falls back to one day");
        expect(Start(BriefingRange.Since, Now.AddDays(-9)) == Now.AddDays(-7) &&
            Start(BriefingRange.Since, Now.AddHours(-3)) == Now.AddHours(-3),
            "since last check respects the retention boundary");
        expect(Start(BriefingRange.Week, Now) == Now.AddDays(-7) && Start(BriefingRange.Day, Now) == Now.AddDays(-1),
            "explicit day and week ranges ignore the checkpoint");

        // A fixed synthetic zone avoids assumptions about the machine running the tests.
        TimeZoneInfo.TransitionTime Change(int month, int day, int hour) =>
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, hour, 0, 0), month, day);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31), TimeSpan.FromHours(1), Change(3, 29, 1), Change(10, 25, 2));
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test", TimeSpan.Zero, "Test", "Winter", "Summer", [rule]);
        DateTimeOffset Evening(DateTimeOffset at) => DailyBriefing.Start(BriefingRange.Overnight, at, null, zone);
        var autumn = new DateTimeOffset(2026, 10, 25, 8, 0, 0, TimeSpan.Zero);
        expect(Now - Evening(Now) == TimeSpan.FromHours(13) && autumn - Evening(autumn) == TimeSpan.FromHours(15),
            "overnight starts at local 6 pm across both daylight saving changes");
        var six = new DateTimeOffset(2026, 6, 2, 18, 0, 0, TimeSpan.FromHours(1));
        expect(Evening(six) == six && Evening(six.AddTicks(-1)) == six.AddDays(-1),
            "the overnight boundary rolls over at local 6 pm");
    }

    private static void Outstanding(Action<bool, string> expect)
    {
        var active = new AgentEntry(Design, "Studio", "Active", "Still drawing", Now)
        {
            Questions = [new("new", Now, "Choose a finish?", true),
                new("old", Now.AddDays(-2), "Which paper?", true),
                new("sent", Now.AddHours(-3), "Which file?", true)]
        };
        var error = new AgentEntry("local:printer", "Studio", "Error", "Out of paper", Now.AddMinutes(-3));
        var review = new AgentEntry(Editor, "Layout", "Idle", "Proof ready", Now.AddMinutes(-1)) { Completed = true };
        var pulse = new PulseSnapshot([review, active, error, active], Now, null);
        var profile = new Profile { PulseThreads = [Design, Editor, error.Id, Design] };
        var history = new BriefingHistory(null);
        history.Configure(profile.PulseThreads, false);
        history.Observe(pulse);
        var inbox = new AttentionInbox(null);
        var raw = inbox.Build(pulse, profile);
        var queue = raw with { Items = raw.Items.Select(i => i.QuestionKey == "sent"
            ? i with { Delivery = ReplyState.Queued } : i).ToArray() };
        DailyBriefing Build() => DailyBriefing.Build(pulse, queue, profile.PulseThreads, false, history);
        var view = Build();
        expect(view.Glance==DailyBriefing.GlanceFor(pulse,queue,profile.PulseThreads,false,history),
            "desktop and briefing totals agree");
        expect(view is { Decisions: 3, Errors: 1, Reviews: 1, Selected: 3, Active: 1, Changed: 3, Finished: 1, CanMark: true },
            "duplicate sources count once while each open question keeps its identity");
        expect(view.Pending.Select(row => row.Request?.QuestionKey ?? row.Kind)
            .SequenceEqual(["old", "new", "Error", "sent", "Review"]),
            "oldest unanswered request leads, then errors, delivery status and review");
        expect(view.Pending[0] is { Codex: true, Detail: "Which paper?" } &&
            view.Pending[3].Request?.Delivery == ReplyState.Queued && !view.Pending[4].Codex,
            "the original request and its delivery state survive the summary");
        expect(view.Updates.Select(r => r.Id).SequenceEqual([Design, Editor, error.Id]) &&
            view.Updates.Select(r => r.Name).Distinct().Count() == 3 && view.Running.Single().Id == Design,
            "progress is newest first and identical agent names are distinguishable");
        var overview = view.Overview().ToArray();
        expect(overview.Length == 6 && overview.Count(row => row.Id == Design) == 4 &&
            overview.Count(row => row.Id == Editor) == 1 && overview.Count(row => row.Id == error.Id) == 1,
            "overview combines duplicate updates but keeps a question and progress at the same timestamp");
        expect(history.Mark(view.Checked), "mark the displayed briefing caught up");
        var caughtUp = Build();
        expect(caughtUp.Changed == 0 && !caughtUp.CanMark && caughtUp.Pending.SequenceEqual(view.Pending) &&
            caughtUp.Running.Single().Id == Design && caughtUp.Overview().Count() == 6,
            "catching up does not answer old questions, acknowledge errors, review reports or hide running work");
        expect(caughtUp.Resume?.Id==Design,"resume keeps the most recently active source after catching up");
        expect(history.Reset() && Build().Changed == 3, "reset restores recent progress without changing attention");
        expect(inbox.Mark(raw, raw.Items.Single(i => i.Kind == "Review"), false) &&
            DailyBriefing.Build(pulse, inbox.Build(pulse, profile), profile.PulseThreads, false, history)
                is { Reviews: 0, Finished: 1 },
            "reviewing a report removes its action but keeps completion history");
    }

    private static void Progress(Action<bool, string> expect)
    {
        var history = new BriefingHistory(null);
        history.Configure([Editor], false);
        var latest = new AgentEntry(Editor, "Print", "Active", "Preparing cover", Now);
        AgentEntry Done(DateTimeOffset at) => latest with { Status = "Idle", Completed = true, Updated = at };
        var recent = Done(Now.AddMinutes(-1));
        var pulse = new PulseSnapshot([latest], Now, null)
        {
            Recent = [recent, recent, Done(Now.AddDays(-1)), Done(Now.AddDays(-6)),
                Done(Now.AddDays(-7)), Done(Now.AddDays(-8)), Done(Now.AddSeconds(1))]
        };
        history.Observe(pulse);
        DailyBriefing Range(BriefingRange range) =>
            DailyBriefing.Build(pulse, AttentionSnapshot.Empty, [Editor], false, history, range);
        expect(Range(BriefingRange.Day) is { Changed: 1, Finished: 1 } &&
            Range(BriefingRange.Week) is { Changed: 1, Finished: 3 },
            "day and week use exclusive lower bounds, deduplicate completions and reject future stamps");
        expect(Range(BriefingRange.Week).Updates.Single() is { Source: "VS Code", Finished: 3, Detail: "Preparing cover" },
            "one provider can complete several tasks before a new run");
        var stale = pulse with { Agents = [latest with { Status = "Stale", Summary = "Unverified" }] };
        var previous = DailyBriefing.Build(stale, AttentionSnapshot.Empty, [Editor], false, history);
        expect(previous.Running.Length == 0 && previous.Updates.Single().Detail == "" &&
            previous is { Unavailable: 1, CanMark: false, Warning: not null },
            "old observations cannot borrow live details or imply a stale agent is running");
    }

    private static void Boundaries(Action<bool, string> expect)
    {
        var active = new AgentEntry(Design, "Private title", "Active", "Private detail", Now);
        var other = new AgentEntry(Editor, "Other", "Error", "Hidden", Now);
        var pulse = new PulseSnapshot([active, other], Now, null);
        var queue = new AttentionSnapshot([new(other, "Error")], Now, null, false, 0);
        var history = new BriefingHistory(null);
        history.Configure([Design, Editor], false);
        history.Observe(pulse);
        var privateView = DailyBriefing.Build(pulse, queue, [Design, Editor], true, history);
        expect(privateView.Glance==DailyBriefing.GlanceFor(pulse,queue,[Design,Editor],true,history),
            "desktop and briefing keep the same private boundary");
        expect(privateView is { Active: 1, Errors: 1, Private: true, CanMark: false, Changed: 0, Warning: null } &&
            privateView.Checked == default && privateView.From == default && privateView.Resume==null && !privateView.Overview().Any(),
            "private display exposes counts only, even when handed unredacted source data");
        expect(DailyBriefing.Build(pulse, queue, [Design, "invalid"], false, history)
            is { Selected: 1, Changed: 1, Errors: 0, Pending.Length: 0 },
            "a changed selection removes stale inbox items and history from view");
        expect(DailyBriefing.Build(pulse, queue, [], false, history) is { Glance: null, CanMark: false } &&
            DailyBriefing.Build(new([], default, null), queue, [Design], false, history) is { CanMark: false, Warning: null },
            "empty selection and initial polling cannot advance the checkpoint");
        var failed = DailyBriefing.Build(pulse with { Error = "Sensitive failure" }, queue, [Design], false, history);
        expect(!failed.CanMark && failed.Warning != null && !failed.Warning.Contains("Sensitive"),
            "failed provider blocks catch-up and conceals diagnostic text");
        var incomplete = DailyBriefing.Build(pulse, queue with { Error = "Private path" }, [Design], false, history);
        expect(!incomplete.CanMark && incomplete.Warning != null && !incomplete.Warning.Contains("Private path"),
            "incomplete inbox cannot be marked caught up");
        var partial = pulse with { Agents = [active with { QuestionCheckIncomplete = true }] };
        foreach (var at in new DateTimeOffset?[] {null,default(DateTimeOffset),Now.AddMinutes(1)})
        {
            var invalid=DailyBriefing.Build(pulse with { Agents=[active with {Updated=at}] },queue,[Design],false,history);
            expect(invalid is {Active:0,Running.Length:0,Unavailable:1,CanMark:false} &&
                invalid.Glance!.Contains("Check"), "stale progress cannot conceal missing or invalid live timestamps");
        }
        expect(DailyBriefing.Build(partial, queue, [Design, Editor], false, history)
            is { Unavailable: 2, Pending.Length: 0, CanMark: false, Warning: not null },
            "missing agents and incomplete questions are counted without reviving absent inbox rows");
    }
}
