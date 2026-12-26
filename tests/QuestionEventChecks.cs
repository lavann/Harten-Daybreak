using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Daybreak;

internal static class QuestionEventChecks
{
    private static readonly DateTimeOffset Now = new(2030, 10, 14, 8, 21, 0, TimeSpan.Zero);
    private const string Async = "request_user_input_async", Sync = "request_user_input", Call = "call_example";

    private static string Line(object payload, string type = "response_item") =>
        JsonSerializer.Serialize(new { timestamp = Now, type, payload });
    private static string Ask(string args, string name = Async, string ns = "functions", string status = "completed") =>
        Line(new { type = "function_call", name, @namespace = ns, status, call_id = Call, arguments = args });
    private static string Output(string output) => Line(new { type = "function_call_output", call_id = Call, output });
    private static string Envelope(string key, string answer, bool declined = false) =>
        "<send_user_message_question_reply>\n" +
        JsonSerializer.Serialize(new[] { new { questionItemId = key, question = "Private prompt", answer, declined } }) +
        "\n</send_user_message_question_reply>";
    private static string Message(string text, string role = "user", string type = "input_text") =>
        Line(new { type = "message", role, content = new[] { new { type, text } } });
    private static IReadOnlyList<QuestionEvent> Parse(string line, bool privacy = false) =>
        QuestionEvents.Parse(Encoding.UTF8.GetBytes(line), privacy);

    internal static void Run(Action<bool, string> expect)
    {
        const string args = """
            {"questions":[{"title":"**Ready**  to ship?","options":["private choice"]},
                          {"title":"Review https://example.invalid/canary"}]}
            """;
        var call = Ask(args);
        var questions = Parse(call);
        expect(questions is [{ Action: QuestionAction.Ask, Index: 0, Text: "Ready to ship?", Synchronous: false },
            { Action: QuestionAction.Ask, Index: 1 }] && questions.All(q => q.CallId == Call && q.At == Now),
            "completed function call creates one indexed question per entry");
        expect(!questions[1].Text.Contains("canary") && questions.All(q => !q.Text.Contains("private choice")),
            "only cleaned question titles are exposed");
        var hidden = Parse(call, true);
        expect(hidden.Count == 2 && hidden.All(q => q.Text == ""), "private mode returns no titles");
        var limit = string.Concat(Enumerable.Repeat("sample question ", 256)).TrimEnd() + "?";
        var lengths = Parse(Ask(JsonSerializer.Serialize(new { questions = new[]
            { new { title = limit }, new { title = limit + "!" } } })));
        expect(lengths is [{ RequiresCodex: false }, { RequiresCodex: true }] &&
            lengths[0].Text.Length == 4096 && lengths[0].Text == limit && !lengths[1].Text.Contains("sample"),
            "a complete 4096-character question is available and an oversized one directs the user to Codex");
        expect(Parse(Ask(args, ns: "")).Count == 2 &&
            Parse(Line(new { type = "function_call", name = Async, call_id = Call, arguments = args })).Count == 2,
            "empty and omitted functions namespace");
        expect(Parse(Ask(args, "functions.request_user_input_async")) is [{ Synchronous: false }, { Synchronous: false }],
            "recognize fully qualified functions tool");
        expect(Parse(Ask("""{"questions":[{"title":"<hidden>"}]}""")) is [{ Text.Length: > 0 } fallback] &&
            !fallback.Text.Contains("hidden"), "generic label after redaction");
        expect(Parse(Ask("""{"questions":[null,{"title":"Second"}]}""")) is [{ Index: 1 }],
            "malformed questions cannot renumber later entries");
        expect(Parse(Ask("""{"questions":[{"header":"Label","id":"Choice_A","question":"Which example?"}]}""", Sync))
            is [{ Action: QuestionAction.Ask, Text: "Which example?", Synchronous: true, FieldId: "Choice_A" }],
            "synchronous ID and question field");
        expect(Parse(Ask(args, Sync)).All(q => q.Synchronous) && Parse(Ask(args, Sync)).Count == 2,
            "synchronous title fallback");

        string key = JsonSerializer.Serialize(new object[] { Async, Call, 1 });
        string envelope = Envelope(key, "private answer");
        foreach (var line in new[] { Message(envelope), Line(new { type = "user_message", message = envelope }, "event_msg") })
        {
            expect(QuestionEvents.IsCandidate(Encoding.UTF8.GetBytes(line)), "prefilter accepts escaped envelopes");
            expect(Parse(line) is [{ Action: QuestionAction.Answer, Index: 1, CallId: Call, Text: "", Synchronous: false }],
                "user envelope supplies an exact key and no answer text");
            expect(Parse(line).SequenceEqual(Parse(line, true)), "answer matching is independent of privacy");
        }
        expect(Parse(Message(Envelope(key, "", declined: true))) is
            [{ Action: QuestionAction.Cancel, Index: 1, Text: "" }], "declined question is not an answer");
        expect(Parse(Output("""{"accepted":false}""")) is [{ Action: QuestionAction.Cancel, Index: -1 }],
            "failed delivery revokes a call");
        expect(Parse(Ask(args, status: "cancelled")) is [{ Action: QuestionAction.Cancel, Index: -1 }],
            "explicit cancellation is keyed to the call");
        expect(Parse(Output("""{"answers":{"choice":{"answers":["private selection"]}}}""")) is
            [{ Action: QuestionAction.Answer, Index: -1, CallId: Call, Text: "", Synchronous: true, FieldId: "choice" }],
            "only synchronous asks with the exact field ID can consume the answer");
        expect(Parse(Output("""{"answers":{"one":{"answers":["a"]},"two":{"answers":[]},"Three":{"answers":["b"]}}}"""), true)
            is [{ FieldId: "one", Text: "", Index: -1 }, { FieldId: "Three", Text: "", Index: -1 }],
            "partial synchronous replies leave unanswered fields alone");

        foreach (string invalid in new[]
        {
            "", "{", call[..^2], call + " {}", Ask("{"), Ask("[]"), Ask(args, ns: "unrelated"),
            Ask(args, name: "similar_" + Async), Ask(args, status: "in_progress"), Ask(args).Replace(Call, ""),
            Ask(args).Replace(Call, "../file"), Ask(args).Replace(Call, new string('x', 257)),
            Ask(JsonSerializer.Serialize(new { questions = Enumerable.Repeat(new { title = "Q" }, 65) })),
            new string(' ', 512 * 1024) + call, Message("Question?"), Message("Quoted " + envelope),
            Message(envelope + " trailing text"), Message(envelope, role: "assistant"), Message(envelope, type: "output_text"),
            Message(Envelope(key, "  ")), Message(Envelope(key.Replace(Async, Sync), "yes")),
            Message(Envelope("""["request_user_input_async","call_example",-1]""", "yes")),
            Message(Envelope("""["request_user_input_async","call_example",0,1]""", "yes")),
            Message(Envelope("not JSON", "yes")), Output("""{"accepted":true}"""), Output(envelope),
            Output("declined"), Output("""{"answers":{}}"""), Output("""{"answers":{"choice":{"answers":[]}}}"""),
            Output("""{"answers":{"choice":{"answers":[" "]}}}"""),
            Output("""{"accepted":true,"accepted":false}""")
        })
            expect(Parse(invalid).Count == 0, "unverified data cannot create or resolve a question");
    }
}
