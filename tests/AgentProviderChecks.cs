using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Daybreak;

internal static class AgentProviderChecks
{
    private const string Thread = "aaaaaaaa-0000-4000-8000-000000000017";
    private const string Local = "local:example-worker";
    private static readonly DateTimeOffset Now = new(2030, 10, 14, 8, 21, 0, TimeSpan.Zero);

    private static string Feed(string status = "Active", string stamp = "2030-10-14T08:21:00Z",
        int count = 1, int version = 1) => JsonSerializer.Serialize(new
    {
        version,
        agents = Enumerable.Repeat(new
        {
            id = "example-worker", name = "Example worker", status, updated = stamp,
            summary = "Review https://example.invalid/canary", url = "https://example.invalid/ignored"
        }, count)
    });

    internal static void Run(string folder, Action<bool, string> expect)
    {
        var example = new LocalJsonProvider(Path.Combine(AppContext.BaseDirectory, "examples"));
        expect(example.Choices() is [{ Id: "example-worker", Name: "Local · Example worker" }],
            "the example in the provider guide works with the bundled reader");
        foreach (string id in new[] { Thread, Thread.ToUpperInvariant(), Local, "other-source:Worker_A.1", "x:9" })
            expect(AgentProviders.ValidId(id), "accept stable local or Codex selection");
        foreach (string? id in new[] { null, "", Guid.Empty.ToString(), " " + Thread, "Upper:x", "9x:key",
            "local:", "local:../file", "local:a/b", @"local:a\b", "local:a:b", "local:two words",
            "https://example.invalid", new string('x', 33) + ":a", "test:" + new string('a', 65) })
            expect(!AgentProviders.ValidId(id), "reject malformed or unsafe provider ID");
        expect(AgentEntry.ConversationUrl(Local) == null && AgentEntry.ConversationUrl("local:" + Thread) == null,
            "namespaced IDs cannot open a Codex link");

        // Both the Codex home and feed location are isolated from the actual user.
        string root = Path.Combine(folder, "provider-fixtures");
        string home = Path.Combine(root, "codex");
        string sessions = Path.Combine(home, "sessions");
        string rollout = Path.Combine(sessions, $"rollout-test-{Thread}.jsonl");
        string feed = Path.Combine(root, "agents.json");
        Directory.CreateDirectory(sessions);
        try
        {
            File.WriteAllText(rollout, JsonSerializer.Serialize(new
            {
                type = "event_msg", timestamp = Now.AddMinutes(-1),
                payload = new { type = "turn_complete", last_agent_message = "Example finished" }
            }) + "\n");
            var providers = new AgentProviders(home, root);
            string[] ids = [Thread, Local, "absent:one"];
            new Profile { PulseThreads = ids }.Save(root);
            expect(Profile.Load(root).PulseThreads.SequenceEqual(ids), "retain unavailable provider IDs across restarts");
            var discovered = providers.Choices();
            expect(discovered.Count == 3 && discovered.Any(c => c.Id == Thread) &&
                discovered.Any(c => c.Id == "claude:latest") && discovered.Any(c => c.Id == "vscode:all"),
                "Codex discovery and optional source choices without a feed");
            expect(providers.Read([Local], false, Now).Agents is [{ Status: "Unknown" }], "missing feed fallback");

            File.WriteAllText(feed, Feed());
            expect(providers.Choices().Any(x => x is { Id: Local, Name: "Local · Example worker" }),
                "local choices expose a provider-qualified ID and label");
            var mixed = providers.Read([Thread, Local, Local], false, Now);
            expect(mixed.Error == null && mixed.Agents is
                [{ Id: Local, Status: "Active" }, { Id: Thread, Status: "Idle", Summary: "Example finished" }],
                "sort providers together and deduplicate selections");
            expect(!mixed.Agents[0].Summary.Contains("canary") && mixed.Agents[0].Summary.StartsWith("Review"),
                "clean local excerpts before display");
            var hidden = providers.Read(ids, true, Now);
            expect(hidden.Agents.Count == 3 && hidden.Agents.All(row => row.Name == "" && row.Summary == ""),
                "private display hides cached, local and unavailable agent details");
            expect(providers.Read([Thread.ToUpperInvariant()], false, Now).Agents.Single().Summary == "Example finished",
                "legacy uppercase selections resolve after leaving privacy");
            expect(providers.Read(["absent:one"], false, Now).Agents is [{ Id: "absent:one", Status: "Unknown" }],
                "uninstalled providers retain an unavailable row");

            AgentEntry At(int minutes) => providers.Read([Local], false, Now.AddMinutes(minutes)).Agents.Single();
            expect(At(10).Status == "Active" && At(11).Status == "Stale", "age local activity after ten minutes");
            expect(At(-3).Status == "Unknown", "reject implausible future activity");
            File.WriteAllText(feed, Feed("Waiting", "2030-10-14T09:21:00+01:00"), Encoding.UTF8);
            expect(At(0).Updated == Now && At(0).Status == "Waiting" && At(11).Status == "Stale",
                "read UTF-8 BOM and timestamps with explicit offsets");

            var tooMany = Enumerable.Range(0, 101).Select(i => new
            {
                id = i == 0 ? "example-worker" : $"worker-{i}", name = "Worker", status = "Active", updated = Now
            });
            foreach (string invalid in new[] { "{", "null", Feed(version: 2), Feed("Bogus"),
                Feed(stamp: "2030-10-14T08:21:00"), Feed(count: 2),
                Feed().Replace("example-worker", "../path"), new string(' ', 256 * 1024) + Feed(),
                JsonSerializer.Serialize(new { version = 1, agents = tooMany }) })
            {
                File.WriteAllText(feed, invalid);
                var snapshot = providers.Read([Local, Thread], false, Now);
                expect(providers.Choices().Where(c => !c.Id.Contains(':') || c.Id.StartsWith("local:")).ToArray()
                    is [{ Id: Thread }] && snapshot.Error == null && snapshot.Agents is
                    [{ Id: Local, Status: "Unknown" }, { Id: Thread, Status: "Idle" }],
                    "invalid or oversized feed leaves Codex usable");
            }
            File.WriteAllText(feed, Feed("Idle"));
            expect(At(12).Status == "Idle", "recover after a corrected feed without aging completed work");
        }
        finally
        {
            File.Delete(rollout);
            File.Delete(feed);
            File.Delete(Path.Combine(root, "state.json"));
            File.Delete(Path.Combine(root, QuestionTracker.FileName));
            Directory.Delete(sessions);
            Directory.Delete(home);
            Directory.Delete(root);
        }

        var broken = new BrokenProvider();
        var registry = new AgentProviders([broken, new ExtraRowsProvider()]);
        expect(registry.Choices() is [{ Id: "example:one" }], "isolate discovery failures");
        var result = registry.Read(["example:one"], true, Now);
        expect(result.Agents is [{ Id: "example:one", Status: "Waiting", Name: "", Summary: "" }] && broken.Reads == 0,
            "registry enforces redaction, skips unselected providers and rejects unsolicited rows");
        var partial = registry.Read(["example:one", "broken:one"], false, Now);
        expect(partial.Error == null && partial.Agents is
            [{ Id: "example:one", Name: "Worker" }, { Id: "broken:one", Status: "Unknown" }],
            "provider failures and matching bare IDs stay isolated");
    }

    private sealed class BrokenProvider : IAgentProvider
    {
        public string Prefix => "broken";
        internal int Reads { get; private set; }
        public IReadOnlyList<ThreadChoice> Choices() => throw new IOException();
        public PulseSnapshot Read(IReadOnlyList<string> selected, bool privacy, DateTimeOffset now)
        {
            Reads++;
            throw new IOException();
        }
    }

    private sealed class ExtraRowsProvider : IAgentProvider
    {
        public string Prefix => "example";
        public IReadOnlyList<ThreadChoice> Choices() => [new("one", "Worker", Now)];
        public PulseSnapshot Read(IReadOnlyList<string> selected, bool privacy, DateTimeOffset now) =>
            new([new("one", "Worker", "Waiting", "Needs attention", now),
                new("two", "Unselected", "Error", "Ignore", now)], now, null);
    }
}
