using System;
using System.Collections.Generic;
using System.Linq;

namespace Daybreak;

internal static class AttentionFilterChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        var now = new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var agent = new AgentEntry("local:opaque-worker", "Helper 12", "Waiting", "Select a build", now);
        var first = new AttentionItem(agent, "Decision") { QuestionKey = "hidden-question-one" };
        var second = new AttentionItem(agent with { Summary = "Choose a branch" }, "Decision")
            { QuestionKey = "hidden-question-two", Delivery = ReplyState.Queued };
        var error = new AttentionItem(agent with { Name = "Helper 120", Status = "Error", Summary = "Build failed" }, "Error");
        var report = new AttentionItem(agent with { Name = "Reviewer 3", Status = "Idle", Summary = "Café ready" }, "Review");
        var original = new[] { first, second, error, report };
        var source = new AttentionSnapshot(original.ToArray(), now, "hidden-provider-warning", true, 1);
        AttentionResults Filter(string kind = "All", string query = "", bool privacy = false) =>
            new AttentionFilter(kind, query).Apply(source, privacy);

        var all = Filter();
        expect(all.HiddenDecisions == 0 && all.Items.SequenceEqual(original, ReferenceEqualityComparer.Instance),
            "all attention items keep their order and original click targets");
        expect(Filter(query: " \t\n\u2003").Items.Count == 4, "blank and Unicode whitespace have no effect");
        expect(Filter("Decision") is { Items.Count: 2, HiddenDecisions: 0 }, "decisions include each sibling");
        expect(Filter("Review") is { Items: [{ Kind: "Review" }], HiddenDecisions: 2 }, "reviews exclude both decisions");
        expect(Filter("Error", "build") is { Items: [{ Kind: "Error" }], HiddenDecisions: 2 }, "combine type and query");
        expect(Filter("decision") is { Items.Count: 0, HiddenDecisions: 2 }, "kind filters are exact");
        var one = Filter(query: " UNANSWERED\tBUILD\nhelper\u2003Decision  ");
        expect(one.HiddenDecisions == 1 && one.Items.Count == 1 && ReferenceEquals(one.Items[0], first),
            "match every word across the visible name, summary, label and kind");
        expect(Filter(query: "branch build") is { Items.Count: 0, HiddenDecisions: 2 },
            "terms cannot be distributed across siblings");
        expect(Filter(query: "CAFÉ").Items.Single() == report, "case-insensitive Unicode search");
        expect(Filter(query: "queued").Items.Single() == second, "search the delivery label");
        expect(Filter(query: "h12").Items.SequenceEqual([first, second]), "short alias excludes longer numbers");
        expect(Filter(query: "H12 branch").Items.Single() == second, "combine exact alias with summary terms");
        foreach (string hidden in new[] { agent.Id, "opaque-worker", first.QuestionKey!, source.Error!, "Waiting" })
            expect(Filter(query: hidden).Items.Count == 0, "no matching on internal fields or hidden metadata");
        foreach (string query in new[] { "", "build", "unmatched" })
            expect(Filter(query: query, privacy: true) is { Items.Count: 0, HiddenDecisions: 0 },
                "privacy returns no rows or match information");

        var live = new AttentionFilter(Query: "build");
        var before = live.Apply(source, false);
        var added = first with { QuestionKey = "new-key" };
        var after = live.Apply(source with { Items = [added, error, second, added] }, false);
        expect(before.Items.SequenceEqual([first, error]) && before.HiddenDecisions == 1 &&
            after.Items.SequenceEqual([added, error, added], ReferenceEqualityComparer.Instance) && after.HiddenDecisions == 1,
            "a live update uses fresh targets, preserves duplicates and leaves prior results alone");
        expect(live.Apply(AttentionSnapshot.Empty, false) is { Items.Count: 0, HiddenDecisions: 0 },
            "cleared snapshot has no lingering rows");
        expect(source.Items.SequenceEqual(original, ReferenceEqualityComparer.Instance) && source.CanUndo &&
            source.Unavailable == 1 && source.Decisions == 2, "filtering never changes inbox state or global counts");
    }
}
