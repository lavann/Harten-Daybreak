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
            _ticks += Stopwatch.GetTimestamp() - start;
            _bytes += GC.GetAllocatedBytesForCurrentThread() - before;
            _reads++;
            Check(snapshot, ids, completed);
        }

        internal void Report(int count, string scenario)
        {
            double milliseconds = _ticks * 1000d / Stopwatch.Frequency / _reads;
            Console.WriteLine(FormattableString.Invariant(
                $"{count,3} threads | {scenario,-11} | {_reads,2} reads | {milliseconds,8:F3} ms/read | {_bytes / _reads,9} B/read"));
        }
    }
}
