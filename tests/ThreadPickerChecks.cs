using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal static class ThreadPickerChecks
{
    private static readonly DateTimeOffset At = new(2025, 6, 15, 14, 30, 0, TimeSpan.Zero);
    private static string Id(int n) => $"00000000-0000-4000-8000-{n:D12}";

    internal static void Run(string folder, Action<bool, string> expect)
    {
        CheckDiscovery(folder, expect);
        CheckViews(expect);
    }

    private static void CheckDiscovery(string folder, Action<bool, string> expect)
    {
        string home = Directory.CreateDirectory(Path.Combine(folder, "picker-" + Guid.NewGuid().ToString("N"))).FullName;
        string sessions = Directory.CreateDirectory(Path.Combine(home, "sessions", "2025", "06", "15")).FullName;
        var files = new Dictionary<string, (string Text, DateTime Written)>();
        void Write(string path, string text, int minutesAgo)
        {
            File.WriteAllText(path, text);
            File.SetLastWriteTimeUtc(path, At.AddMinutes(-minutesAgo).UtcDateTime);
            files.Add(path, (text, File.GetLastWriteTimeUtc(path)));
        }
        void Rollout(int n, string text, int minutesAgo) =>
            Write(Path.Combine(sessions, $"rollout-example-{Id(n)}.jsonl"), text, minutesAgo);
        static string Line(object value) => JsonSerializer.Serialize(value) + "\n";
        static string Header(int n, object source, string? threadSource = null) => Line(new
        {
            timestamp = At.AddDays(-3), type = "session_meta",
            payload = new { id = Id(n), source, thread_source = threadSource }
        });
        static string Activity(int minutesAgo, int offsetHours = 0) => Line(new
        {
            timestamp = At.AddMinutes(-minutesAgo).ToOffset(TimeSpan.FromHours(offsetHours)), type = "event_msg",
            payload = new { type = "agent_message", message = "Synthetic private message" }
        });
        try
        {
            Write(Path.Combine(home, "session_index.jsonl"),
                Line(new { id = Id(1), thread_name = "Guardian review", updated_at = At.AddDays(-2) }) +
                Line(new { id = Id(2), thread_name = "Build check", updated_at = At.AddHours(1) }) +
                Line(new { id = Id(3), thread_name = "Quality review", updated_at = At }) + "{", 0);

            // A long-running parent can have an older filesystem timestamp than
            // a closed background process. Neither a touch nor a title change is a turn.
            Rollout(1, Header(1, "cli", "user") + Activity(100) + Activity(0, -5), 120);
            Rollout(2, Header(2, "cli", "guardian_review") + Activity(20), -60);
            Rollout(3, Header(3, new { subagent = new { other = "guardian" } }) + Activity(2), 1);
            Rollout(4, Header(4, "cli", "subagent") + Activity(4), 5);
            Rollout(5, Header(5, new { subagent = new { thread_spawn = new { parent_thread_id = Id(1), depth = 1 } } }) +
                Activity(5), 6);
            Rollout(6, Header(6, new { subagent = new { other = "research" } }) + Activity(6), 7);
            Rollout(7, Header(7, "vscode", "agent_created_thread") + Activity(7), 8);
            Rollout(8, Header(8, "cli", "future_source") + Activity(8), 9);
            Rollout(9, Header(9, "cli", "user"), 9);
            Rollout(10, "", 10);
            Rollout(11, Header(99, "cli", "guardian_review") + Activity(11), 12);
            Rollout(12, Activity(3) + "{\"timestamp\":\"2025-06-15T18:00:00Z\",oops}\n" +
                "{\"type\":\"event_msg\",\"timestamp\":\"invalid\"}\n" +
                "{\"type\":\"event_msg\",\"timestamp\":\"2025-06-15T19:00:00Z\",\"payload\":", 80);
            Rollout(13, Header(13, "cli", "user") +
                Line(new { timestamp = At.AddHours(-1), type = "response_item", payload = new { output = new string('x', 1048576) } }) +
                Activity(1), 30);

            var choices = new AgentPulse(home).Choices();
            ThreadChoice Item(int n) => choices.Single(c => c.Id == Id(n));
            expect(choices.Count == 13 && choices.Take(4).Select(c => c.Id).SequenceEqual([Id(1), Id(13), Id(3), Id(12)]) &&
                choices.Last().Id == Id(2), "order by recorded activity despite stale writes, touches and old index times");
            expect(Item(1).Updated == At && Item(1).Updated?.Offset == TimeSpan.Zero &&
                Item(1).Name == "Guardian review" && Item(1).Kind == ThreadKind.Conversation,
                "normalise offset activity times and never classify an ordinary conversation by title");
            expect(Item(2).Kind == ThreadKind.Guardian && Item(3).Kind == ThreadKind.Guardian,
                "explicit Guardian review and nested Guardian source metadata");
            expect(Item(4).Kind == ThreadKind.Subagent && Item(5).Kind == ThreadKind.Subagent &&
                Item(6).Kind == ThreadKind.Subagent, "explicit, spawned and other subagent metadata");
            expect(new[] { 7, 8, 9, 10, 11, 12 }.All(n => Item(n).Kind == ThreadKind.Conversation),
                "agent-created, unknown, unclassified and mismatched-ID threads remain discoverable");
            expect(Item(9).Updated == At.AddMinutes(-9) && Item(10).Updated == At.AddMinutes(-10),
                "header-only and empty files fall back to write time without treating creation as activity");
            expect(Item(12).Updated == At.AddMinutes(-3) && Item(13).Updated == At.AddMinutes(-1),
                "use the last good timestamp across malformed records, a partial append and a large earlier record");
            expect(choices.All(c => !c.Name.Contains("Synthetic private", StringComparison.Ordinal)) &&
                Directory.EnumerateFiles(home, "*", SearchOption.AllDirectories).Count() == files.Count &&
                files.All(p => File.GetLastWriteTimeUtc(p.Key) == p.Value.Written && File.ReadAllText(p.Key) == p.Value.Text),
                "discovery exposes no message-derived title and neither writes state nor changes fixture rollouts");
        }
        finally { Directory.Delete(home, recursive: true); }
    }

    private static void CheckViews(Action<bool, string> expect)
    {
        var chat = new ThreadChoice(Id(1), "Build notes", At.AddMinutes(-3));
        var collision = chat with { Id = "11111111-0000-4000-8000-000000000001" };
        var labels = ThreadChoice.ForPicker([chat, collision, chat with { Id = Id(2) }], suffix: true);
        expect(labels.Select(t => t.Name).Distinct().Count() == 3 && labels.All(t => t.Name.StartsWith("Build notes · ")) &&
            labels[2].Name == "Build notes · 000002", "keep duplicate titles readable and distinct even when short IDs collide");
        var review = new ThreadChoice(Id(2), "Build review", At.AddMinutes(-1)) { Kind = ThreadKind.Guardian };
        var worker = new ThreadChoice(Id(3), "Build worker", At.AddMinutes(-2)) { Kind = ThreadKind.Subagent };
        var feed = new ThreadChoice("local:example", "Local · Build", At);
        var missingTime = new ThreadChoice(Id(4), "Zinc", null);
        var archive = new ThreadChoice(Id(5), "Archive", At.AddMinutes(-4));
        ThreadChoice[] choices = [missingTime, worker, archive, review, chat, feed];
        var selected = new HashSet<string>([chat.Id, worker.Id, review.Id, Id(99)], StringComparer.Ordinal);
        List<ThreadChoice> Show(ThreadView view, ThreadSort sort = ThreadSort.Recent, string query = "") =>
            ThreadPicker.Visible(choices, selected, view, sort, query);
        expect(Show(ThreadView.Threads).SequenceEqual([feed, chat, archive, missingTime]),
            "default threads include local feeds and conversations with unknown dates last");
        expect(Show(ThreadView.Selected).SequenceEqual([review, worker, chat]) &&
            Show(ThreadView.Subagents).SequenceEqual([worker]) && Show(ThreadView.Reviews).SequenceEqual([review]),
            "selected spans the categories while subagents and reviews remain separate");
        expect(Show(ThreadView.All).SequenceEqual([feed, review, worker, chat, archive, missingTime]) &&
            Show(ThreadView.All, ThreadSort.Oldest).SequenceEqual([archive, chat, worker, review, feed, missingTime]),
            "chronological sorts keep undated choices last in either direction");
        expect(Show(ThreadView.All, ThreadSort.Name).SequenceEqual([archive, chat, review, worker, feed, missingTime]),
            "name sorting crosses categories");
        expect(Show(ThreadView.Threads, ThreadSort.Oldest, "BUiLD").SequenceEqual([chat, feed]) &&
            Show(ThreadView.Reviews, ThreadSort.Recent, "worker").Count == 0,
            "search narrows only the active category without losing the selected sort");
        expect(Show(ThreadView.All, ThreadSort.Oldest, "Build").Where(row => !selected.Contains(row.Id)).Take(1)
            .SequenceEqual([feed]) && Show(ThreadView.All, ThreadSort.Name, "Build").Take(2).SequenceEqual([chat, review]),
            "the visible rows provide the exact filtered order for bulk selection");
        expect(selected.SetEquals([chat.Id, worker.Id, review.Id, Id(99)]) && choices[0] == missingTime,
            "filtering and sorting preserve hidden and unavailable IDs and leave the input snapshot intact");
        string[] original = [worker.Id, Id(99), review.Id, chat.Id];
        expect(ThreadPicker.SaveOrder(original, Show(ThreadView.All), selected).SequenceEqual(original),
            "opening and saving a reordered picker does not reset the existing Pulse selection");
        selected.Remove(worker.Id);
        selected.Add(feed.Id);
        expect(ThreadPicker.SaveOrder(original, choices, selected).SequenceEqual([Id(99), review.Id, chat.Id, feed.Id]),
            "save retains hidden and missing IDs in order, drops deselections and appends newly selected agents");
        var many = Enumerable.Range(1000, 108).Select(n => new ThreadChoice(Id(n), "Build", At.AddMinutes(-n))).ToArray();
        var bulk = ThreadPicker.Visible(many, selected, ThreadView.Threads, ThreadSort.Oldest, "build")
            .Where(c => !selected.Contains(c.Id)).Take(100 - selected.Count).ToArray();
        expect(bulk.Length == 96 && bulk.First().Id == Id(1107) && bulk.Last().Id == Id(1012),
            "bulk selection starts with visible oldest matches and leaves room for hidden selections");
    }
}
