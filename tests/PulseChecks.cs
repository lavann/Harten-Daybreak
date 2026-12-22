using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Daybreak;

// All records are fictional. Every reader gets an explicit, isolated home.
internal static class PulseChecks
{
    private static readonly DateTimeOffset Now = new(2030, 5, 6, 12, 0, 0, TimeSpan.Zero);
    private const string First = "aaaaaaaa-0000-4000-8000-000000000001";
    private const string Second = "bbbbbbbb-0000-4000-8000-000000000002";
    private const string Missing = "cccccccc-0000-4000-8000-000000000003";

    private static string Line(string type, object payload, int minutesAgo = 0) =>
        JsonSerializer.Serialize(new { timestamp = Now.AddMinutes(-minutesAgo), type, payload }) + "\n";

    private static string Event(string type, int minutesAgo = 0) => Line("event_msg", new { type }, minutesAgo);
    private static string Response(object payload, int minutesAgo = 0) => Line("response_item", payload, minutesAgo);
    private static string Message(string text, string phase = "commentary", string role = "assistant") =>
        Response(new { type = "message", role, phase, content = new[] { new { type = "output_text", text } } });

    private static AgentEntry Read(string jsonl, bool truncated = false, DateTimeOffset? at = null) =>
        TurnSample.Parse(Encoding.UTF8.GetBytes(jsonl), truncated, false).Entry(First, "Example", at ?? Now);

    internal static void Run(string folder, Action<bool, string> expect)
    {
        CheckRecords(expect);
        CheckLinks(expect);
        CheckTime(expect);
        CheckRedaction(expect);
        CheckDirectory(folder, expect);
    }

    private static void CheckLinks(Action<bool, string> expect)
    {
        expect(AgentEntry.ConversationUrl(First) == $"codex://threads/{First}", "link uses the exact local ID");
        expect(AgentEntry.ConversationUrl(Second.ToUpperInvariant()) == $"codex://threads/{Second}", "link uses canonical form");
        foreach (string? id in new[] { null, "", "new", Guid.Empty.ToString(), First + "?view=review", First + "/extra",
                     $"codex://threads/{First}", First + " ", First + "#fragment", "{" + First + "}", First.Replace("-", "") })
            expect(AgentEntry.ConversationUrl(id) == null, "invalid row cannot supply a shell target");
    }

    private static void CheckRecords(Action<bool, string> expect)
    {
        string active = Message("Working on the draft");
        string done = Line("event_msg", new { type = "task_complete", last_agent_message = "Draft ready" });
        expect(Read("") is { Status: "Unknown", Updated: null }, "empty rollout has no activity");
        expect(Read(active + done) is { Status: "Idle", Summary: "Draft ready" }, "newest completion wins");
        expect(Read(done + Event("task_started")) is { Status: "Active", Summary: "Turn in progress. No update yet." },
            "new turn does not inherit previous summary");
        expect(Read(active + Event("turn_aborted")) is { Status: "Idle", Summary: "Turn interrupted." },
            "interrupted turn is no longer active");
        expect(Read(Event("turn_complete")) is { Status: "Idle", Summary.Length: > 0 }, "empty completion fallback");
        var earlier = Read(done + Event("turn_started") + Event("task_complete"));
        expect(earlier.Status == "Idle" && earlier.Summary.StartsWith("Earlier update") && earlier.Summary.Contains("Draft ready"),
            "silent completion labels prior reports explicitly");
        expect(Read(Event("task_failed")) is { Status: "Error", Summary.Length: > 0 }, "failure fallback");
        expect(Read(Event("approval_request")) is { Status: "Waiting", Summary.Length: > 0 }, "approval needs input");
        expect(Read(active + Response(new { type = "function_call", name = "request_user_input", arguments = "private" }))
            is { Status: "Waiting", Summary: "Working on the draft" }, "waiting keeps the latest public update");

        string item = Line("event_msg", new
        {
            type = "item_completed",
            item = new { type = "AgentMessage", phase = "final_answer", content = new[] { new { type = "Text", text = "Finished" } } }
        });
        expect(Read(item).Summary == "Finished", "completed agent message content");
        expect(Read(Line("event_msg", new { type = "agent_message", message = "Checking" })).Summary == "Checking",
            "agent message event content");
        expect(Read(active.Replace("\n", "\r\n") + "{\"timestamp\":").Summary == "Working on the draft",
            "incomplete final line ignored after CRLF");
        expect(Read(active + done.TrimEnd()).Status == "Active", "unterminated record waits for newline");
        expect(Read(done, truncated: true).Status == "Unknown", "discard a possibly cut first record");
        expect(Read("broken tail\n" + done, truncated: true).Summary == "Draft ready", "recover after a cut first record");
        string bad = "bad json\n[]\nnull\n{}\n{\"timestamp\":\"not a date\"}\n" + done.TrimEnd() + " {}\n";
        expect(Read(active + bad).Summary == "Working on the draft", "invalid records cannot mask valid activity");
        expect(Read(active + Message(new string('x', 512 * 1024))).Summary == "Working on the draft",
            "skip oversized records");
    }

    private static void CheckTime(Action<bool, string> expect)
    {
        expect(Read(Event("turn_started", -3)).Status == "Unknown", "future timestamp does not imply activity");
        expect(Read(Event("turn_started", 10)).Status == "Active", "ten minute boundary is inclusive");
        expect(Read(Event("turn_started", 11)).Status == "Stale", "abandoned open turn goes stale");
        expect(Read(Event("request_user_input", 11)).Status == "Stale", "old input request goes stale");
        expect(Read(Event("task_complete", 60)).Status == "Idle", "completed turn remains idle");

        static string Sleep(long duration) => Response(new
        {
            type = "function_call", @namespace = "clock", name = "sleep",
            arguments = JsonSerializer.Serialize(new { duration_ms = duration })
        }, 15);
        string pause = Sleep(30 * 60 * 1000);
        var row = Read(pause);
        expect(row.Status == "Active" && row.Summary.Contains("Scheduled pause"), "scheduled sleep stays active");
        expect(Read(pause, at: Now.AddMinutes(16)).Status == "Active", "grace period begins at scheduled wake");
        expect(Read(pause, at: Now.AddMinutes(26)).Status == "Stale", "no activity after grace period goes stale");
        expect(Read(Sleep(43200001)).Status == "Stale", "excessive sleep cannot suppress staleness");
        expect(Read(pause + Response(new { type = "function_call_output", output = "not public" }, 12)).Status == "Stale",
            "newer tool result supersedes sleep");
    }

    private static void CheckRedaction(Action<bool, string> expect)
    {
        string log = Message("Public progress") + Message("hidden", phase: "analysis") + Message("hidden", role: "user")
            + Response(new { type = "reasoning", summary = "hidden" })
            + Response(new { type = "function_call", name = "example", arguments = "hidden" })
            + Response(new { type = "function_call_output", output = "hidden" });
        expect(Read(log).Summary == "Public progress", "only visible assistant updates are displayed");
        expect(!Read(Line("event_msg", new { type = "user_message", message = "hidden" })).Summary.Contains("hidden"),
            "prompt never becomes the fallback");
        expect(TurnSample.Clean("  **Ready**\n\tfor   review <internal>hidden", 240) == "Ready for review",
            "collapse whitespace and omit metadata");
        expect(TurnSample.Clean("Ready " + new string((char)96, 3) + "hidden", 240) == "Ready", "omit fenced content");
        string shortened = Read(Message(string.Concat(Enumerable.Repeat("words for a long summary ", 30)))).Summary;
        expect(shortened.Length <= 241 && shortened.EndsWith('…'), "long summaries have a bounded preview");
        string unicode = TurnSample.Clean("123456789😀abc", 10);
        expect(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(unicode)) == unicode, "truncation preserves surrogate pairs");
        foreach (var sample in new[]
        {
            "https://example.invalid/canary", @"C:\canary\file.txt", "/home/canary/project", "canary@example.invalid",
            "canary012345678901234567890123456789", "Bearer canary", "API_KEY=canary", "password: canary",
            """{"password":"canary"}""", "token: Bearer canary"
        })
            expect(!Read(Message("Update " + sample)).Summary.Contains("canary"), "sensitive preview value redacted");
    }

    private static void CheckDirectory(string folder, Action<bool, string> expect)
    {
        string sessions = Path.Combine(folder, "sessions");
        string nested = Path.Combine(sessions, "example");
        var files = new List<string>();
        string Write(string path, string contents, int age = 0)
        {
            files.Add(path);
            File.WriteAllText(path, contents);
            File.SetLastWriteTimeUtc(path, Now.UtcDateTime.AddMinutes(-age));
            return path;
        }

        Directory.CreateDirectory(nested);
        try
        {
            var empty = new AgentPulse(folder).Read([Missing], false, Now);
            expect(empty.Error != null && empty.Agents.Single().Status == "Unknown", "empty local home fallback");
            Write(Path.Combine(folder, "session_index.jsonl"), "invalid\n" +
                JsonSerializer.Serialize(new { id = First, thread_name = "Old title" }) + "\n" +
                JsonSerializer.Serialize(new { id = First.ToUpperInvariant(), thread_name = "Review https://example.invalid/canary" }) + "\n{");
            Write(Path.Combine(sessions, "rollout-not-an-id.jsonl"), Event("task_failed"));
            Write(Path.Combine(sessions, $"rollout-old-{First}.jsonl"), Event("task_failed"), 2);
            string path = Write(Path.Combine(nested, $"rollout-test-{First}.jsonl"), Message("Draft ready"), 1);
            string other = Write(Path.Combine(nested, $"rollout-test-{Second}.jsonl"), Event("approval_request"));
            var pulse = new AgentPulse(folder);
            var choices = pulse.Choices();
            expect(choices.Count == 2 && choices[0].Id == Second && choices[0].Name == "Thread bbbbbbbb",
                "unique local sessions sorted by modification time with unindexed fallback");
            expect(choices[1].Name.StartsWith("Review") && !choices[1].Name.Contains("canary"),
                "newest indexed title is sanitized despite incomplete index tail");
            var rows = pulse.Read([First, First, Missing, Second], false, Now);
            expect(rows.Checked == Now && rows.Error == null &&
                   rows.Agents.Select(x => x.Status).SequenceEqual(new[] { "Waiting", "Active", "Unknown" }),
                "deduplicate selected agents, choose newest rollout, sort by priority");
            var hidden = pulse.Read([First, Missing], true, Now.AddSeconds(1));
            expect(hidden.Agents.Count == 2 && hidden.Agents.All(x => x.Name == "" && x.Summary == "") &&
                   hidden.Agents.First().Status == "Active", "privacy clears cached details and missing-file fallback");
            var privateFirst = new AgentPulse(folder);
            privateFirst.Read([First], true, Now);
            var visible = privateFirst.Read([First], false, Now.AddSeconds(1)).Agents.Single();
            expect(visible.Name == choices[1].Name && visible.Summary == "Draft ready", "leaving privacy reloads names and summaries");

            AgentEntry Current(int seconds) => pulse.Read([First], false, Now.AddSeconds(seconds)).Agents.Single();
            expect(Current(2).Summary == "Draft ready", "refresh after privacy excludes unselected rows");
            File.AppendAllText(path, Event("task_complete").TrimEnd());
            expect(Current(3).Status == "Active", "incomplete append cannot finish a turn");
            File.AppendAllText(path, "\n");
            expect(Current(4).Status == "Idle", "appending newline invalidates the cached sample");
            File.WriteAllText(path, Event("task_started"));
            File.SetLastWriteTimeUtc(path, Now.UtcDateTime);
            expect(Current(5).Status == "Active", "shorter replacement invalidates cache");
            File.WriteAllText(path, Event("task_started", 1));
            File.SetLastWriteTimeUtc(path, Now.UtcDateTime.AddSeconds(4));
            expect(Current(6).Updated == Now.AddMinutes(-1), "same size with new timestamp invalidates cache");
            expect(Current(601).Status == "Stale", "cached activity ages without another write");

            File.WriteAllText(path, Message("Recent public progress") +
                Response(new { type = "function_call_output", output = new string('x', 80 * 1024) }));
            expect(Current(602).Summary == "Recent public progress", "widen a cut 64 KiB tail to a complete message");
            File.WriteAllText(path, Message("Outside the read limit") +
                Response(new { type = "function_call_output", output = new string('x', 1024 * 1024) }) + Event("exec_command_end", -10));
            expect(Current(603) is { Status: "Active", Summary: "Turn in progress. No update yet." },
                "bounded tail scan does not expose an older message");
            File.Delete(other);
            expect(pulse.Read([Second], false, Now.AddSeconds(604)).Agents.Single().Status == "Unknown",
                "deleted rollout no longer reports cached activity");
        }
        finally
        {
            foreach (var file in files) File.Delete(file);
            Directory.Delete(nested);
            Directory.Delete(sessions);
        }
    }
}
