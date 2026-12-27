using System;
using System.Linq;

namespace Daybreak;

internal static class ActivityTimelineChecks
{
    internal static void Run(Action<bool,string> expect)
    {
        const string codex = "11111111-1111-4111-8111-111111111111";
        const string claude = "claude:latest", code = "vscode:all", json = "local:studio";
        string[] choice = [codex,claude,code,json];
        var time = new DateTimeOffset(2030,5,18,10,30,0,TimeSpan.Zero);
        AgentEntry Agent(string id, string status, int seconds, string text="Report") =>
            new(id,AgentProviders.Source(id),status,text,time.AddSeconds(seconds));
        var session = new ActivityTimeline(null);
        session.Configure(choice,false);
        session.Rules.Put(ActivityRule.Create("*","Error","performance"));
        session.Rules.Put(ActivityRule.Create("*","Completed","bookmark"));
        session.Rules.Put(ActivityRule.Create("codex","Question",null));
        session.Rules.Put(ActivityRule.Create("vscode","Active",null));
        var start = new PulseSnapshot([Agent(code,"Idle",0),Agent(claude,"Active",-2),Agent(codex,"Active",0),
            Agent(json,"Idle",-4),Agent("local:unselected","Waiting",0)],time,null);
        expect(session.Observe(start).Count==0 && session.Events.Count==4 && session.Events.All(e => e.Initial) &&
            session.Latest.Agents.Count==4,"baseline includes only selected sources and never sends alerts");
        var finished = Agent(code,"Idle",3,"Task finished") with { Completed=true };
        var next = new PulseSnapshot([Agent(claude,"Error",2),Agent(codex,"Active",0) with
            { Questions=[new("first",time.AddSeconds(4),"Which draft?")] },finished,Agent(json,"Waiting",1)],
            time.AddSeconds(6),null) { Recent = [
                finished with {Name="Editor workspace",Summary="Finished"},
                Agent(code,"Active",1),Agent(code,"Error",-1),Agent("vscode:other","Error",3)] };
        var results = session.Observe(next);
        expect(results.Count==3 && results.Count(r=>r.Trigger=="Question")==1 &&
            results.Count(r=>r.Trigger=="Active")==1 &&
            session.Filter("VS Code","All","").Count()==3,
            "capture a quick editor task between polls without duplicate aggregate activity");
        expect(session.Filter("All","Completed","").Single().Bookmarked &&
            session.Filter("All","Saved","").Single().Id==code &&
            session.Filter("Codex","Needs input","draft").Count()==1,
            "automatic bookmarks and questions while working appear in the filtered timeline");
        var offer = session.Filter("Claude Code","Suggested","").Single();
        expect(session.CanOffer(offer.Number,offer.Suggestions.Single()) &&
            !session.CanOffer(offer.Number,offer.Suggestions.Single() with { Action="daybreak-files" }),
            "only a real event and the specific current suggestion can be opened");
        int total = session.Events.Count;
        expect(session.Observe(next with { Checked=time.AddSeconds(10) }).Count==0 &&
            session.Observe(start).Count==0 && session.Events.Count==total,"repeat and older polls never replay");
        session.Rules.SetPaused(true);
        expect(!session.CanOffer(offer.Number,offer.Suggestions.Single()),"pausing revokes pending actions");
        session.Rules.SetPaused(false);
        session.ClearUnmarked();
        expect(session.Events.Count==1 && session.Events[0].Bookmarked,"clear keeps bookmarks");
        session.Configure(choice,true);
        expect(session.Events.Count==0 && session.Observe(next).Count==0 &&
            session.Latest.Recent.Count==0 && session.Latest.Agents.All(r=> r.Name=="" && r.Summary=="" && r.Questions.Count==0),
            "privacy clears history, names, recent activity, questions and suggestions");
        session.Configure([json],false);
        expect(session.Observe(next).Count==0 && session.Events.Single().Id==json,"selection and privacy reset baselines");
        var first = session.Events.Single().Number;
        expect(session.Bookmark(first),"save a local update");
        for(int i=10;i<510;i++) session.Observe(new([Agent(json,"Active",i,$"Step {i}")],time.AddSeconds(i),null));
        expect(session.Events.Count==ActivityTimeline.Limit && session.Events[0].Detail=="Step 509" &&
            session.Events[^1].Number==first,"history is bounded and evicts unmarked events first");
        session.Configure([],false);
        expect(session.Events.Count==0 && session.Latest.Agents.Count==0,"disconnect clears history and actions");
        ThreadChoice[] available = choice.Select(i=>new ThreadChoice(i,AgentProviders.Source(i),time)).ToArray();
        expect(ThreadPicker.Visible(available,choice.ToHashSet(),ThreadView.Sources,ThreadSort.Name,"").Count==3 &&
            ThreadPicker.Visible(available,choice.ToHashSet(),ThreadView.Sources,ThreadSort.Name,"Claude").Single().Id==claude,
            "the Sources tab includes non-Codex providers even when no editor is open");
    }
}
