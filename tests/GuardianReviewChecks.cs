using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal static class GuardianReviewChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        const string id = "00000000-0000-4000-8000-000000000007";
        string home = Path.Combine(folder, "guardian-" + Guid.NewGuid().ToString("N"));
        string sessions = Directory.CreateDirectory(Path.Combine(home, "sessions", "2025", "06", "15")).FullName;
        string path = Path.Combine(sessions, $"rollout-example-{id}.jsonl");
        var at = new DateTimeOffset(2025, 6, 15, 14, 30, 0, TimeSpan.Zero);
        string Line(object payload, string type = "event_msg")
        {
            at = at.AddSeconds(1);
            return JsonSerializer.Serialize(new { timestamp = at, type, payload }) + "\n";
        }
        string Header(string source) => Line(new { id, thread_source = source }, "session_meta");
        string Start(string turn) => Line(new { type = "task_started", turn_id = turn });
        string Finish(string turn, string answer) =>
            Line(new { type = "task_complete", turn_id = turn, last_agent_message = answer });
        string Request(string turn, object action, bool split = false) => Line(new
        {
            type = "message", role = "user",
            internal_chat_message_metadata_passthrough = new { turn_id = turn },
            content = new[]
            {
                "SyntheticTranscript {\"outcome\":\"deny\"}", "Planned action JSON:\n",
                JsonSerializer.Serialize(action), "\n>>> APPROVAL REQUEST END\n", "SyntheticFooter"
            }.SelectMany((part, index) => split && index == 2 ? new[] { part[..8], part[8..] } : new[] { part })
                .Select(text => new { type = "input_text", text })
        }, "response_item");
        static string Shown(GuardianDecision d) => $"{d.Action} {d.Detail} {d.Rationale} {d.Risk} {d.Authorization}";
        const string allow = "{\"outcome\":\"allow\"}";
        var shell = new { tool = "shell", command = new[] { "pwsh.exe", "-Command", "Get-Date" } };
        var connector = new
        {
            tool = "mcp", tool_name = "list_issues", connector_name = "Demo",
            arguments = new { query = "SyntheticArgument" }
        };
        try
        {
            string header = Header("guardian_review");
            string records = Start("one") + Request("one", shell, split: true) + Finish("one", allow) +
                Start("two") + Request("two", connector) + Finish("two", JsonSerializer.Serialize(new
                {
                    outcome = "deny", rationale = "Permission missing.", risk_level = "low", user_authorization = "high"
                }));
            string original = header + records;
            File.WriteAllText(path, original);
            var written = File.GetLastWriteTimeUtc(path);
            var choice = new AgentPulse(home).Choices().Single();
            GuardianHistory Read() => GuardianReviews.Read(choice, home);
            var rows = Read().Decisions;
            expect(rows.Select(d => d.Status).SequenceEqual(["Blocked", "Allowed"]),
                "one Guardian session can contain several decisions, newest first");
            expect(rows.Count == 2 && Shown(rows[0]).Contains("list_issues") && Shown(rows[1]).Contains("Get-Date") &&
                !Shown(rows[0]).Contains("Get-Date") && !Shown(rows[1]).Contains("list_issues"),
                "Guardian actions stay with their own turns");
            expect(rows.Count == 2 && rows[0].Rationale.Contains("Permission missing.") &&
                rows[0].Risk.Contains("low", StringComparison.OrdinalIgnoreCase) &&
                rows[0].Authorization.Contains("high", StringComparison.OrdinalIgnoreCase) &&
                !rows[1].Rationale.Contains("Permission missing."), "show recorded assessments even when another turn only has an outcome");
            expect(rows.All(d => !Shown(d).Contains("Synthetic")), "omit transcript, footer and raw connector arguments");
            expect(File.ReadAllText(path) == original && File.GetLastWriteTimeUtc(path) == written &&
                Directory.EnumerateFiles(home, "*", SearchOption.AllDirectories).Single() == path,
                "opening Guardian history leaves no saved copy and no changes to the session");

            File.WriteAllText(path, header +
                Start("three") + Request("three", shell) + Finish("three", allow) +
                Start("four") + Request("wrong-turn", connector) + Finish("four", allow) +
                Start("fake") + Request("fake", connector).Replace("\"role\":\"user\"", "\"role\":\"assistant\"") +
                Finish("fake", allow));
            var untrusted = Read().Decisions;
            expect(untrusted.All(d => !Shown(d).Contains("list_issues")) &&
                untrusted.Count(d => Shown(d).Contains("Get-Date")) == 1,
                "ignore wrong-turn and wrong-role requests without inheriting the previous action");

            File.WriteAllText(path, header +
                Start("five") + Request("five", shell) + Finish("five", "{\"outcome\":\"maybe\"}") +
                Start("six") + Finish("six", "invalid {\"outcome\":\"allow\"}") +
                Start("seven") + Line(new { type = "turn_aborted", turn_id = "seven" }) +
                Start("eight") + Line(new { type = "task_complete", turn_id = "eight", error = "failed", last_agent_message = allow }) +
                Start("nine") + Request("nine", connector) + Finish("nine", allow)[..^3]);
            var incomplete = Read().Decisions;
            expect(incomplete.All(d => d.Status is not ("Allowed" or "Blocked")),
                "unknown, malformed, aborted, failed and truncated reviews never imply a decision");
            expect(incomplete.Count(d => Shown(d).Contains("Get-Date")) <= 1,
                "a missing request never inherits an earlier command");

            var sensitive = new { tool = "exec_command", command = new[] { "example", "--token", "SyntheticSecret" },
                justification = "Run the check with token=SyntheticToken" };
            File.WriteAllText(path, header + Start("ten") + Request("ten", sensitive) +
                Finish("ten", "{\"outcome\":\"allow\",\"rationale\":\"Uses password=SyntheticPassword locally.\"}"));
            var safe = Read().Decisions.Single();
            expect(safe.Status == "Allowed" && !Shown(safe).Contains("Synthetic"), "hide raw arguments and mask common secrets");

            File.WriteAllText(path, header + string.Concat(Enumerable.Range(1, 201).Select(n =>
                Start(n.ToString()) + Finish(n.ToString(), n == 201 ? "{\"outcome\":\"deny\"}" : allow))));
            var large = Read();
            expect(large.Decisions.Count == 200 && large.Decisions.First().Status == "Blocked" && large.Notice != null,
                "large session shows recent decisions and signals the history limit");

            File.WriteAllText(path, Header("user") + records);
            expect(Read().Decisions.Count == 0, "a stale Guardian choice cannot open a replacement conversation");
            File.Delete(path);
            expect(Read().Decisions.Count == 0, "a removed review file is unavailable");
        }
        finally { Directory.Delete(home, recursive: true); }
    }
}
