using System;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class FocusChecks
{
    internal static void Run(string root, Action<bool,string> expect)
    {
        const string chat = "00000000-0000-4000-a000-000000000031";
        const string other = "00000000-0000-4000-a000-000000000032";
        const string worker = "local:example-worker";
        var at = new DateTimeOffset(2026,10,14,8,21,0,TimeSpan.Zero);
        var area = new WorkspaceBounds(0,0,1080,768);
        var old = new Workspace(Guid.NewGuid().ToString(), "Example", at,
            [new WorkspaceWindow("test","Example app","test","sample","screen",area,area,"Normal")]);
        var mixed = old with { AgentIds = [worker, chat] };
        var project = mixed with { OpenThreadId = chat };
        var profile = new Profile { PulseThreads = [chat,worker,other] };
        var data = new PulseSnapshot([
            new AgentEntry(other,"Tester 2","Waiting","Decide.",at),
            new AgentEntry(worker,"Local · Example worker","Active","Checking.",at),
            new AgentEntry(chat,"Tester 1","Idle","Finished.",at)
        ], at, null);
        var focus = new WorkspaceFocus();
        var same = ThreadChoice.ForPicker([new(chat,"Review",at),new(other,"Review",at),new(worker,"Build",at)]);
        expect(same[0].Name != same[1].Name && same[0].Id == chat && same[1].Id == other && same[2].Name == "Build",
            "equal titles with overlapping ID prefixes are distinguishable without changing link targets");
        expect(focus.Filter(profile,data) == data && old.Valid,"older workspace has no filter");
        expect(project.Valid && mixed.Valid, "optional links accept mixed providers");
        expect(!(project with { OpenThreadId = worker }).Valid, "feed cannot request navigation");
        expect(!(project with { OpenThreadId = other }).Valid, "open target has to belong to workspace");
        expect(!(mixed with { AgentIds = [chat,chat] }).Valid,"no duplicate associations");
        expect(!(mixed with { AgentIds = ["local:bad path"] }).Valid,"no malformed associations");
        expect(!(mixed with { AgentIds = Enumerable.Range(1,101).Select(n => $"local:id{n}").ToArray() }).Valid,
            "workspace limit matches the Pulse limit");
        expect(focus.OnRestore(mixed,true,profile,data) == null, "linking alone never opens the conversation");
        expect(focus.Filter(profile,data).Agents.Select(a=>a.Id).SequenceEqual([worker,chat]),"preserve Pulse priority and membership");
        expect(focus.OnRestore(project,false,profile,data) == null && focus.Current == mixed, "partial restore preserves focus");
        expect(focus.OnRestore(project,true,profile,data) == chat,"explicit Codex target after full restore");
        expect(focus.OnRestore(null,true,profile,data) == null && focus.Current == mixed,"undo restores focus only");
        expect(focus.OnRestore(project,true,profile with { PulseThreads = [other] },data) == null,"deselection revokes opening");
        expect(focus.Filter(profile with { PulseThreads = [other] },data).Agents.Count == 0,"deselection revokes visibility");
        expect(focus.OnRestore(project,true,profile,data with { Agents = [] }) == null,"unavailable thread stays closed");
        var privacy = profile with { PulsePrivate=true };
        expect(focus.OnRestore(project,true,privacy,data) == null && focus.Filter(privacy,data).Scope != project.Name,
            "private mode never opens or names the workspace");
        focus.Updated(project.Id,null);
        expect(focus.Current == null, "removing workspace clears active filter");
        var saved = new WorkspaceStore().Put(project);
        saved.Save(root);
        var roundtrip = WorkspaceStore.Load(root).Items.Single();
        expect(roundtrip.OpenThreadId == chat && roundtrip.AgentIds.SequenceEqual([worker,chat]),
            "links and explicit navigation survive save and load");
        expect(!File.ReadAllText(Path.Combine(root,WorkspaceStore.FileName)).Contains("Checking."),
            "workspace stores no local report content");
        profile.Save(root);
        expect(Profile.Load(root).PulseThreads.SequenceEqual(profile.PulseThreads),"provider selections round trip");
        var index = StartIndex.Core(profile,data,new StartLibrary()).ToArray();
        expect(index.Any(x=>x.Key=="status:"+worker) && !index.Any(x=>x.Key=="thread:"+worker),"status entry is separate from launch actions");
        expect(!StartIndex.Core(privacy,data,new StartLibrary()).Any(x=>x.Kind=="Agents"),"no search entries while private");
        expect(!data.Agents[1].CanOpen && data.Agents[2].CanOpen,"only Codex rows can open");
    }
}
