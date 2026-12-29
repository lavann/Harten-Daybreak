using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

// An optional comparison of synchronous Pulse reads. All fixtures live under
// the test runner's temporary directory, including both provider roots.
internal static class PulseBenchmark
{
    private static readonly DateTimeOffset Now = new(2030, 5, 6, 12, 0, 0, TimeSpan.Zero);
    private const string Active = """
        {"timestamp":"2030-05-06T12:00:00Z","type":"event_msg","payload":{"type":"agent_message","message":"Checking example files"}}
        """ + "\n";
    private const string Complete = """
        {"timestamp":"2030-05-06T12:00:25Z","type":"event_msg","payload":{"type":"task_complete","last_agent_message":"Example finished"}}
        """ + "\n";

    internal static void Run(string folder)
    {
        Compare(folder, 20);
        Compare(folder, 100);
        LargeSession(folder);
    }

    // Frequent tool updates can push the latest visible message past both
    // short tail reads. Count transient allocations separately from live RAM.
    private static void LargeSession(string folder)
    {
        const string id = "00000000-0000-4000-8000-000000000001";
        string home = Path.Combine(folder, Path.GetRandomFileName());
        string sessions = Path.Combine(home, "sessions");
        string path = Path.Combine(sessions, $"rollout-sample-{id}.jsonl");
        Directory.CreateDirectory(sessions);
        try
        {
            File.WriteAllText(path, Active + JsonSerializer.Serialize(new {
                timestamp = Now, type = "response_item",
                payload = new { type = "function_call_output", output = new string('x', 320 * 1024) }
            }) + "\n");
            var pulse = new AgentPulse(home, home);
            string[] ids = [id];
            var updates = new Sample();
            for (int i = 0; i <= 20; i++)
            {
                File.AppendAllText(path, Active.Replace("agent_message", "exec_command_begin"));
                long before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                var snapshot = pulse.Read(ids, false, Now);
                if (i > 0) updates.Record(start, before);
                Check(snapshot, ids, false);
                if (snapshot.Agents[0].Summary != "Checking example files")
                    throw new InvalidOperationException("Lost the message before a large tool result.");
            }
            updates.Report(1, "Large tail");
        }
        finally
        {
            File.Delete(path);
            File.Delete(Path.Combine(home, QuestionTracker.FileName));
            Directory.Delete(sessions);
            Directory.Delete(home);
        }
    }

    private static void Compare(string folder, int count)
    {
        string home = Path.Combine(folder, Path.GetRandomFileName());
        string sessions = Path.Combine(home, "sessions");
        string index = Path.Combine(home, "session_index.jsonl");
        var ids = Enumerable.Range(1, count).Select(i => $"00000000-0000-4000-8000-{i:D12}").ToArray();
        var paths = ids.Select(id => Path.Combine(sessions, $"rollout-sample-{id}.jsonl")).ToArray();
        Directory.CreateDirectory(sessions);
        try
        {
            File.WriteAllLines(index, ids.Select((id, i) => JsonSerializer.Serialize(new { id, thread_name = $"Example {i}" })));
            foreach (var path in paths) File.WriteAllText(path, Active);

            // Warm up runtime code, then use a fresh reader for each cold scan.
            Check(new AgentProviders(home, folder).Read(ids, false, Now), ids, false);
            var cold = new Sample();
            var unchanged = new Sample();
            var changed = new Sample();
            for (int round = 0; round < 3; round++)
            {
                var providers = new AgentProviders(home, folder);
                cold.Read(providers, ids, 0);
                for (int second = 6; second <= 24; second += 6)
                    unchanged.Read(providers, ids, second);
                File.AppendAllText(paths[0], Complete);
                changed.Read(providers, ids, 30, completed: true);
                File.WriteAllText(paths[0], Active);
            }
            cold.Report(count, "Cold scan");
            unchanged.Report(count, "Unchanged");
            changed.Report(count, "One updated");
        }
        finally
        {
            foreach (var path in paths) File.Delete(path);
            File.Delete(index);
            File.Delete(Path.Combine(folder, QuestionTracker.FileName));
            Directory.Delete(sessions);
            Directory.Delete(home);
        }
    }

    private static void Check(PulseSnapshot snapshot, string[] ids, bool completed)
    {
        if (snapshot.Error != null || snapshot.Agents.Count != ids.Length ||
            !snapshot.Agents.Select(a => a.Id).ToHashSet().SetEquals(ids) ||
            snapshot.Agents.Any(a => a.Status != (completed && a.Id == ids[0] ? "Idle" : "Active")))
            throw new InvalidOperationException("Unexpected synthetic agent count, identity or state.");
    }

    private sealed class Sample
    {
        private long _ticks, _bytes;
        private int _reads;

        internal void Read(AgentProviders providers, string[] ids, int seconds, bool completed = false)
        {
            var at = Now.AddSeconds(seconds);
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            var snapshot = providers.Read(ids, false, at);
            Record(start, before);
            Check(snapshot, ids, completed);
        }

        internal void Record(long start, long before)
        {
            _ticks += Stopwatch.GetTimestamp() - start;
            _bytes += GC.GetAllocatedBytesForCurrentThread() - before;
            _reads++;
        }

        internal void Report(int count, string scenario)
        {
            double milliseconds = _ticks * 1000d / Stopwatch.Frequency / _reads;
            Console.WriteLine(FormattableString.Invariant(
                $"{count,3} {(count == 1 ? "thread " : "threads")} | {scenario,-11} | {_reads,2} reads | {milliseconds,8:F3} ms/read | {_bytes / _reads,9} B/read"));
        }
    }
}
