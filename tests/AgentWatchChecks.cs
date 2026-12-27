using System;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace Daybreak;

internal static class AgentWatchChecks
{
    private const string Selected="aaaaaaaa-0000-4000-8000-000000000001";
    private const string Other="bbbbbbbb-0000-4000-8000-000000000002";

    internal static void Run(string folder,Action<bool,string> expect)
    {
        // Use separate isolated homes even when only one provider is enabled.
        string home=Path.Combine(folder,"watch-fixture");
        string codex=Path.Combine(home,"sessions");
        string claude=Path.Combine(home,".claude");
        string projects=Path.Combine(claude,"projects");
        string project=Path.Combine(projects,"D--Sample");
        string child=Path.Combine(project,"subagents");
        string rollout=Path.Combine(codex,$"rollout-example-{Selected}.jsonl");
        string inactive=Path.Combine(codex,$"rollout-example-{Other}.jsonl");
        string staged=Path.Combine(codex,"sample.tmp");
        string first=Path.Combine(project,Selected+".jsonl");
        string latest=Path.Combine(project,Other+".jsonl");
        string nested=Path.Combine(child,Selected+".jsonl");
        string export=Path.Combine(claude,ClaudeCodeProvider.Export);
        string unrelated=Path.Combine(claude,"settings.json");
        var providers=new AgentProviders(home,home,shell:true);
        var now=DateTimeOffset.UtcNow;
        string line=JsonSerializer.Serialize(new
        {
            type="event_msg",timestamp=now,payload=new { type="turn_complete", last_agent_message="Example" }
        })+"\n";
        using var signal=new AutoResetEvent(false);
        int calls=0;
        var watch=new AgentWatch(()=> { Interlocked.Increment(ref calls); signal.Set(); },home,claude);
        void Wake(string reason) => expect(signal.WaitOne(6000),reason);
        void Quiet(string reason) => expect(!signal.WaitOne(420),reason);
        try
        {
            watch.Configure(["vscode:all","local:worker","claude:bogus","untrusted"],false);
            expect(!watch.Running && !watch.Partial,"unsupported sources start no session watches");
            watch.Configure([Selected,"claude:"+Selected],false);
            expect(!watch.Running && watch.Partial && !Directory.Exists(home),
                "missing homes leave fallback polling available without creating directories");
            Directory.CreateDirectory(codex);
            watch.Prepare(providers);
            expect(watch.Running && watch.Partial,"a missing provider does not disable the other");
            expect(providers.Read([Selected],false,now).Agents is [{Status:"Unknown"}],
                "fixture starts with a missing Codex rollout");
            Directory.CreateDirectory(child);
            watch.Prepare(providers);
            expect(watch.Running && !watch.Partial,"retry on a normal reading picks up new roots");

            File.WriteAllText(inactive,line);
            File.WriteAllText(nested,"{}");
            File.WriteAllText(latest,"{}");
            File.WriteAllText(unrelated,"{}");
            File.WriteAllText(staged,line);
            Quiet("ignore unselected rollouts, Claude sessions, nested subagents, temp and settings files");
            File.Move(staged,rollout);
            Wake("a renamed rollout is available immediately");
            watch.Prepare(providers);
            expect(providers.Read([Selected],false,now.AddSeconds(1)).Agents is [{Completed:true}],
                "a selected new rollout invalidates discovery before the one-minute fallback");
            for (int i=0;i<12;i++) File.AppendAllText(rollout,"\n");
            Wake("a burst of Codex appends wakes the consumer");
            Quiet("one refresh covers the append burst");
            expect(Volatile.Read(ref calls)==2,"coalesce duplicate notifications");
            File.Delete(rollout);
            Wake("deleting a selected rollout requests rediscovery");
            watch.Prepare(providers);
            expect(providers.Read([Selected],false,now.AddSeconds(2)).Agents is [{Status:"Unknown"}],
                "the deleted rollout does not retain a completion");

            File.WriteAllText(first,JsonSerializer.Serialize(new
            {
                type="assistant",sessionId=Selected,timestamp=now,message=new {stop_reason="end_turn"}
            })+"\n");
            Wake("a selected Claude session wakes the consumer");
            expect(providers.Read(["claude:"+Selected],false,now.AddSeconds(3)).Agents is [{Completed:true}],
                "Claude re-reads the actual selected provider data");
            File.WriteAllText(export,"[]");
            Wake("optional Claude export changes wake live selection");
            watch.Configure(["claude:latest"],false);
            File.AppendAllText(latest,"\n");
            Wake("latest follows updates from a different session");
            File.AppendAllText(nested,"\n");
            File.WriteAllText(rollout,line);
            Quiet("latest ignores subagents and unsubscribed Codex activity");

            File.AppendAllText(latest,"\n");
            watch.Configure(["claude:latest"],true);
            File.AppendAllText(export,"\n");
            expect(!watch.Running && !watch.Partial,"private mode releases watchers");
            Quiet("private mode drops pending and new wakeups");
            watch.Configure([Selected.ToUpperInvariant()],false);
            File.AppendAllText(rollout,"\n");
            Wake("re-enable accepts a canonical UUID without case sensitivity");
            File.AppendAllText(rollout,"\n");
            watch.Dispose();
            watch.Configure([Selected],false);
            expect(!watch.Running && !watch.Partial,"disposed watches cannot restart");
            Quiet("disposal cancels a queued refresh");
        }
        finally
        {
            watch.Dispose();
            foreach (string file in new[] {rollout,inactive,staged,first,latest,nested,export,unrelated}) File.Delete(file);
            foreach (string path in new[] {child,project,projects,claude,codex,home})
                if (Directory.Exists(path)) Directory.Delete(path);
        }
    }
}
