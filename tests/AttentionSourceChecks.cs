using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Daybreak;

internal static class AttentionSourceChecks
{
    private const string Thread = "aaaaaaaa-0000-4000-8000-000000000017";
    private static readonly DateTimeOffset Now = new(2030, 10, 14, 8, 21, 0, TimeSpan.Zero);

    private static string Line(string kind, object payload, int age = 0) =>
        JsonSerializer.Serialize(new { timestamp = Now.AddMinutes(-age), type = kind, payload }) + "\n";
    private static string Event(string type, int age = 0) => Line("event_msg", new { type }, age);
    private static string Answer(string phase, string text = "Example delivered", string role = "assistant") =>
        Line("response_item", new { type = "message", role, phase, content = new[] { new { type = "output_text", text } } });
    private static AgentEntry Read(string log, bool privacy = false) =>
        TurnSample.Parse(Encoding.UTF8.GetBytes(log), false, privacy).Entry(Thread, "Example", Now);

    internal static void Run(string folder, Action<bool, string> expect)
    {
        string done = Line("event_msg", new { type = "task_complete", last_agent_message = "Example delivered" });
        string silent = Event("turn_complete");
        string final = Answer("final_answer");
        string old = done + Event("turn_started") + silent;
        expect(Read(old).Summary.StartsWith("Earlier update"), "older report remains explicitly dated");
        foreach (bool privacy in new[] { false, true })
        {
            foreach (string report in new[]
            {
                done, Event("turn_started") + final + silent,
                Line("event_msg", new { type = "turn_complete", last_agent_message = "Saved" }),
                Line("event_msg", new { type = "item_completed", item = new
                    { type = "AgentMessage", phase = "final_answer", content = new[] { new { type = "Text", text = "Saved" } } } }) + silent
            })
            {
                var row = Read(report, privacy);
                expect(row is { Status: "Idle", Completed: true, PendingInput: false } &&
                    (!privacy || (row.Name == "" && row.Summary == "")), "confirmed report survives privacy without text");
            }

            foreach (string log in new[]
            {
                silent, old, final, final + Event("turn_aborted"), final + Event("task_failed"),
                Answer("commentary") + silent, Answer("analysis") + silent, Answer("final_answer", role: "user") + silent,
                final + Event("turn_started") + silent, done + Event("task_started"), done.TrimEnd(),
                final + Line("response_item", new { type = "function_call_output", output = "ignored" }) + silent,
                Line("event_msg", new { type = "task_complete", phase = "commentary", last_agent_message = "Checking" }),
                Line("event_msg", new { type = "task_complete", last_agent_message = " \n " }),
                Line("event_msg", new { type = "task_complete", last_agent_message = "https://example.invalid/secret" }),
                Line("event_msg", new { type = "task_complete", last_agent_message = "Done", status = "failed" }),
                Line("event_msg", new { type = "turn_complete", last_agent_message = "Done", success = false }),
                Line("event_msg", new { type = "turn_complete", last_agent_message = "Done" }, -3),
                Line("event_msg", new { type = "agent_message", phase = "final_answer", message = "Prior", turn_id = "a" }) +
                    Line("event_msg", new { type = "task_complete", turn_id = "b" })
            })
                expect(!Read(log, privacy).Completed, "no review without a fresh, visible successful final report");
        }

        string call = Line("response_item", new { type = "function_call", name = "request_user_input_async",
            @namespace = "functions", arguments = "private question" }, 11);
        foreach (var question in new[]
        {
            call, Event("request_user_input", 11), Event("request_user_input_async", 11),
            Event("exec_approval_request", 11), Event("apply_patch_approval_request", 11), Event("approval_request", 11),
            Line("response_item", new { type = "function_call", name = "request_user_input" }, 11)
        })
        {
            expect(Read(question) is { Status: "Stale", PendingInput: true, Completed: false },
                "explicit request remains distinct from stalled work");
            expect(Read(question, true) is { Status: "Stale", PendingInput: true, Summary: "", Name: "" },
                "private request retains only its signal");
        }
        expect(!Read(call).Summary.Contains("private question"), "never display question arguments");
        string asyncQuestion = Line("response_item", new { type = "function_call", name = "request_user_input_async",
            call_id = "example", arguments = "private" });
        string Delivery(string id) => Line("response_item", new { type = "function_call_output",
            call_id = id, output = "{\"accepted\":true}" });
        expect(Read(asyncQuestion + Delivery("example")) is { Status:"Waiting", PendingInput:true },
            "matching async receipt indicates delivery only");
        expect(Read(asyncQuestion + Delivery("example"),true) is { Status:"Waiting", Summary:"", Name:"" },
            "privacy preserves the question handoff without content");
        expect(!Read(asyncQuestion + Delivery("different")).PendingInput &&
            !Read(asyncQuestion + Delivery("example") + Event("user_message")).PendingInput,
            "receipts never revive a resolved or unrelated request");
        expect(Read(Event("approval_request")) is { Status: "Waiting", PendingInput: true }, "new request is pending");
        foreach (var newer in new[]
        {
            Event("user_message"), Event("turn_aborted"), Event("turn_failed"), Event("turn_started"), done,
            Event("request_user_input_response"), Event("approval_response"), Event("exec_command_begin"),
            Event("approval_decision"), Event("request_user_input_result"), Line("turn_context", new { turn_id = "new" }),
            Answer("commentary"), Answer("final_answer", role: "user"),
            Line("response_item", new { type = "function_call_output", output = "private answer" }),
            Line("response_item", new { type = "custom_tool_call_output", output = "private answer" }),
            Line("response_item", new { type = "function_call", name = "unrelated" })
        })
        {
            var row = Read(call + newer);
            expect(!row.PendingInput && row.Status != "Waiting" && !row.Summary.Contains("private answer"),
                "newer activity or resolution supersedes an input request");
        }
        foreach (string log in new[]
        {
            Event("task_started", 11), Event("approval_request", -3),
            Line("event_msg", new { type = "approval_request", decision = "accepted" }),
            Line("event_msg", new { type = "approval_request", approved = false }),
            Line("event_msg", new { type = "request_user_input_async", resolved = true }),
            Line("event_msg", new { type = "request_user_input", answers = new { choice = "sample" } }),
            Line("response_item", new { type = "function_call", name = "request_user_input", status = "completed" }),
            Line("response_item", new { type = "function_call_output", output = "request_user_input" }),
            Answer("commentary", "Approval requested")
        })
            expect(!Read(log).PendingInput, "only an explicitly open input request counts");

        string root = Path.Combine(folder, "attention-sources");
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "agents.json");
        var providers = new AgentProviders(Path.Combine(root, "empty"), root);
        try
        {
            AgentEntry Local(string status, object? completed, string summary, bool privacy = false, int age = 0)
            {
                var item = new { id = "example", name = "Example agent", status, summary, completed, updated = Now.AddMinutes(-age) };
                File.WriteAllText(path, JsonSerializer.Serialize(new { version = 1, agents = new[] { item } }));
                return providers.Read(["local:example"], privacy, Now).Agents.Single();
            }
            expect(Local("Idle", true, "Saved") is { Completed: true, Summary: "Saved" }, "explicit local completion");
            expect(Local("Idle", true, "Saved", true) is { Completed: true, Name: "", Summary: "" },
                "private local report retains its completion evidence");
            foreach (object? value in new object?[] { null, false, "true", 1 })
                expect(!Local("Idle", value, "Saved").Completed, "only a JSON true flag requests review");
            foreach (string status in new[] { "Active", "Waiting", "Error", "Unknown", "Stale" })
                expect(!Local(status, true, "Saved").Completed, "local completion requires Idle");
            foreach (string summary in new[] { "", " \n ", "...", "https://example.invalid/private", "<hidden>" })
                expect(!Local("Idle", true, summary).Completed && !Local("Idle", true, summary, true).Completed,
                    "local report requires a visible summary");
            expect(!Local("Idle", true, "Saved", age: -3).Completed, "future local report is unconfirmed");
            expect(Local("Waiting", false, "", age: 11) is { Status: "Stale", PendingInput: true } &&
                Local("Active", false, "", age: 11) is { Status: "Stale", PendingInput: false },
                "local stale signals distinguish waiting from running");
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(root);
        }
    }
}
