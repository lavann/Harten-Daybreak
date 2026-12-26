using System;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class AnsweredQuestionChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        var root = Directory.CreateDirectory(Path.Combine(folder, "answered")).FullName;
        var path = Path.Combine(root, AttentionInbox.AnsweredFile);
        const string id = "00000000-0000-4000-8000-000000000159";
        const string other = "00000000-0000-4000-8000-000000000160";
        var at = DateTimeOffset.UtcNow;
        var profile = new Profile { PulseThreads = [id, other] };
        var question = new PendingQuestion("original:0", at, "First example", true);
        var sibling = question with { Key = "original:1", Text = "Second example" };
        var agent = new AgentEntry(id, "Example agent", "Active", "Later message", at.AddMinutes(1))
            { Questions = [question, sibling] };
        var otherAgent = agent with { Id = other, Questions = [question] };
        var pulse = new PulseSnapshot([agent, otherAgent], at.AddMinutes(1), null);
        var inbox = new AttentionInbox(root);
        AttentionSnapshot Read() => inbox.Build(pulse, profile);
        try
        {
            var first = Read();
            var row = first.Items.First(i => i.Agent.Id == id && i.QuestionKey == question.Key);
            expect(row.CanAcknowledge && !inbox.AlreadyAnswered(first, row, true) &&
                !inbox.AlreadyAnswered(AttentionSnapshot.Empty, row, false), "reject private and stale local actions");
            foreach (var unsafeRow in new[] { row with { Delivery = ReplyState.Queued },
                row with { Delivery = ReplyState.Unconfirmed }, row with { QuestionKey = null },
                row with { CanAnswer = false }, row with { Kind = "Review" } })
                expect(!inbox.AlreadyAnswered(first with { Items = [unsafeRow] }, unsafeRow, false),
                    "queued answers, permissions and non-questions cannot be dismissed as answered");
            expect(!File.Exists(path) && inbox.AlreadyAnswered(first, row, false), "explicit local acknowledgement");
            var text = File.ReadAllText(path);
            expect(!new[] { id, "original", "example", "Later message" }.Any(text.Contains) &&
                Directory.EnumerateFiles(root).Count() == 1, "only a fingerprint is saved, never a send receipt");
            inbox = new(root);
            var after = Read();
            expect(after.Decisions == 2 && after.RestoreQuestion != null &&
                after.Items.Any(i => i.QuestionKey == sibling.Key) && after.Items.Any(i => i.Agent.Id == other),
                "the exact thread, request and index stay acknowledged after a restart");
            expect(!inbox.RestoreAnswered(after, "wrong", false) &&
                !inbox.RestoreAnswered(after, after.RestoreQuestion!, true) &&
                inbox.Build(pulse, profile with { PulsePrivate = true }) is { Decisions: 2, RestoreQuestion: null },
                "a hidden or stale undo cannot restore an unrelated question");

            pulse = pulse with { Agents = [agent with { Questions = [question] }, otherAgent] };
            expect(Read().Decisions == 1 && ProjectActivity.Agents([id], pulse, Read(), false).Attention == 0,
                "an active agent with only a locally answered question drops out of project attention");
            var renewed = question with { At = at.AddMinutes(2) };
            pulse = pulse with { Agents = [agent with { Questions = [renewed] }, otherAgent] };
            expect(Read() is { Decisions: 2, RestoreQuestion: null }, "a new occurrence is visible even with the same title and request ID");
            pulse = pulse with { Agents = [agent with { Questions = [] }, otherAgent] };
            expect(Read() is { Decisions: 1, RestoreQuestion: null }, "a genuine reply cannot be undone by Daybreak");
            pulse = pulse with { Agents = [agent, otherAgent] };
            expect(inbox.RestoreAnswered(Read(), after.RestoreQuestion!, false) &&
                new AttentionInbox(root).Build(pulse, profile) is { Decisions: 3, RestoreQuestion: null },
                "restore is durable and affects only the chosen acknowledgement");
            File.WriteAllText(path, "broken");
            inbox = new(root);
            expect(Read() is { Decisions: 3, Error: not null }, "invalid local history cannot hide work");
            bool safe = false;
            try { inbox.AlreadyAnswered(Read(), row, false); }
            catch (InvalidDataException) { safe = true; }
            expect(safe && File.ReadAllText(path) == "broken", "damaged history stays untouched");
        }
        finally { File.Delete(path); Directory.Delete(root); }
    }
}
