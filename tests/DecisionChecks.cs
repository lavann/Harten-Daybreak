using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

internal static class DecisionChecks
{
    private const string Id="00000000-0000-4000-8000-000000000123";
    private const string Other="00000000-0000-4000-8000-000000000321";
    private const string Json="""{"session_id":"00000000-0000-4000-8000-000000000123","hook_event_name":"PermissionRequest","cwd":"C:\\Studio","tool_name":"Bash","tool_input":{"command":"dotnet test"}}""";

    // Unique channel and a synthetic sender in this process. No installed
    // hooks, no model calls and no tool execution.
    internal static async Task Run(Action<bool,string> expect)
    {
        var now=DateTimeOffset.UtcNow;
        var codex=new AgentEntry(Id,"Proofing","Active","Testing",now);
        var claude=new AgentEntry("claude:latest","Design","Waiting","Awaiting input",now) {LiveSession=Id};
        var snapshot=new PulseSnapshot([codex,claude],now,null);
        var profile=new Profile{PulseThreads=[Id,claude.Id]};
        var queue=new DecisionQueue(()=>{});
        var prompt=HookProtocol.Parse("codex",Json)!;
        var second=HookProtocol.Parse("claude",Json)!;
        var oldQuestion=new AttentionItem(codex,"Decision"){QuestionKey="older",CanAnswer=true};
        var inbox=new AttentionSnapshot([oldQuestion,new(claude,"Decision")],now,null,false,0);
        queue.Configure(profile,snapshot,true,true);
        var one=queue.Offer(prompt,default);
        var two=queue.Offer(second,default);
        var pending=queue.Include(inbox);
        expect(pending.Decisions==3 && pending.Items.Contains(oldQuestion) &&
            pending.Items.Count(i=>i.PermissionId!=null)==2, "live requests keep unrelated questions and replace only a generic wait");
        var a=pending.Items.First(i=>i.PermissionId!=null&&i.Agent.Id==Id);
        var b=pending.Items.First(i=>i.Agent.Id==claude.Id);
        var ticket=a.PermissionId!.Value;
        expect(!a.CanAnswer && !a.CanAcknowledge && !a.Agent.Summary.Contains("dotnet") &&
            !JsonSerializer.Serialize(pending).Contains("dotnet") && queue.Seconds(ticket)>0,"payload absent from summaries and transcript controls");
        expect(queue.Inspect(ticket)==prompt && queue.Respond(ticket,"allow") && !queue.Respond(ticket,"allow") &&
            await one=="allow" && !two.IsCompleted, "one decision, one connection and one use");
        expect(queue.Respond(b.PermissionId!.Value,"deny") && await two=="deny" && queue.Include(inbox)==inbox,
            "Claude decision independent from same Codex GUID");
        expect(await queue.Offer(prompt with {Session=Other},default)=="","unsupported session deferred");
        var alias=queue.Offer(second,default);
        queue.Configure(profile,new([codex,claude with {LiveSession=Other}],now,null),true,true);
        expect(await alias=="" && queue.Count==0,"changing Claude Latest retires the old session");
        var stale=queue.Offer(prompt,default);
        queue.Configure(profile with {PulsePrivate=true},snapshot,true,true);
        expect(await stale=="" && await queue.Offer(prompt,default)=="" && queue.Count==0,"privacy sends no decision");
        queue.Configure(profile,snapshot,false,true);
        expect(await queue.Offer(prompt,default)=="","disabled provider cannot join a connected one");
        queue.Configure(profile,snapshot,true,true);
        var requests=Enumerable.Range(0,8).Select(_=>queue.Offer(prompt,default)).ToArray();
        expect(await queue.Offer(prompt,default)=="" && queue.Count==8,"excess requests return to the provider");
        queue.Clear();
        expect((await Task.WhenAll(requests)).All(s=>s==""),"shutdown sends no approvals");
        if (!OperatingSystem.IsWindows()) return;
        queue.Configure(profile,snapshot,true,true);
        string channel="Harten.Daybreak.Test."+Guid.NewGuid().ToString("N");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var pipe=new DecisionPipe(queue.Offer,channel,3000);
        async Task Wait(Func<bool> ready)
        {
            while (!ready()) await Task.Delay(10,deadline.Token);
        }
        expect(pipe.Running,"isolated current-user pipe listens");
        foreach(string provider in new[]{"codex","claude"})
        {
            var read=DecisionPipe.Exchange(provider,Json,deadline.Token,channel);
            await Wait(()=>queue.Count==1 || read.IsCompleted);
            var row=queue.Include(inbox).Items.Single(i=>i.PermissionId!=null);
            string decision=provider=="codex" ? "allow" : "deny";
            expect(queue.Inspect(row.PermissionId!.Value)?.Provider==provider &&
                queue.Respond(row.PermissionId.Value,decision) && await read==decision,"provider pipe returns only its explicit choice");
        }
        using(var cut=new CancellationTokenSource())
        {
            var read=DecisionPipe.Exchange("codex",Json,cut.Token,channel);
            await Wait(()=>queue.Count==1);
            var id=queue.Include(inbox).Items.First().PermissionId!.Value;
            cut.Cancel();
            expect(await read=="","cancelled client cannot obtain a decision");
            await Wait(()=>queue.Count==0);
            expect(!queue.Respond(id,"allow"),"disconnected ticket cannot be revived");
        }
        using var timer=new DecisionPipe(queue.Offer,channel+"time",120);
        expect(await DecisionPipe.Exchange("claude",Json,deadline.Token,channel+"time")=="","timeout leaves control with the provider");
        await Wait(()=>queue.Count==0);
        expect(await DecisionPipe.Exchange("codex","{}",deadline.Token,channel)=="","malformed payload never prompts");
    }
}
