using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Daybreak;

internal static class ProjectLaunchChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        var screen = new WorkspaceBounds(0, 0, 1280, 768);
        var key = new string('A', 64);
        var other = new string('B', 64);
        var chrome = new WorkspaceWindow(key, ChromeProfiles.Browser, "session", "title", "screen", screen, screen, "Normal");
        const string chat = "00000000-0000-4000-8000-000000000021";
        var home = new WorkspaceTarget("Web", "https://example.invalid/build?stage=one&version=2", key);
        var docs = new WorkspaceTarget("Web", "https://example.invalid/docs", key);
        var second = home with { ChromeKey = other };
        var normal = home with { ChromeKey = null };
        var explorer = new WorkspaceTarget("Folder", @"C:\Example\Demo");
        var terminal = explorer with { Kind = "Terminal" };
        var old = new Workspace(Guid.NewGuid().ToString(), "Sample project", DateTimeOffset.UtcNow, [chrome], true)
            { AgentIds = [chat], OpenThreadId = chat };
        var workspace = old with { ProjectItems = [home, normal, explorer, second, terminal, docs] };
        var only = workspace with { Windows = [], Reopen = false };
        expect(workspace.Valid && only.Valid && old.Valid && old.ProjectItems.Length == 0, "optional layout or project items");
        expect(!(only with { ProjectItems = [] }).Valid, "no empty workspace");
        expect(!(old with { ProjectItems = null! }).Valid, "reject null items");
        expect(!(old with { ProjectItems = [home, home] }).Valid, "reject duplicate project requests");
        expect(!(old with { ProjectItems = [home with { Value = "file:///C:/unsafe" }] }).Valid,
            "refuse invalid URL in stored project");
        expect(!workspace.Description(false).Contains("example.invalid") &&
            !workspace.Description(false).Contains(explorer.Value) && !workspace.Description(true).Contains("Chrome") &&
            !workspace.Description(true).Contains("Codex"), "no target values in Start or private summaries");
        var layout = workspace.LayoutOnly();
        expect(!layout.Reopen && layout.ProjectItems.Length == 0 && layout.OpenThreadId == null &&
            layout.Windows.SequenceEqual(old.Windows), "layout only will not start apps or conversations");
        expect(ProjectLaunch.Supplies(chrome,home) && !ProjectLaunch.Supplies(chrome,second) &&
            !ProjectLaunch.Supplies(chrome,normal), "match a saved Chrome window to the correct profile only");
        var ordinary = new ProjectLaunch([normal],[normal]);
        expect(ordinary.AwaitBrowser([chrome]) && ordinary.AwaitBrowser([chrome with { App = "Firefox" }]) &&
            !ordinary.AwaitBrowser([]) && !ordinary.AwaitBrowser([chrome with { App = "File Explorer" }]) &&
            !new ProjectLaunch([home, normal],[home, normal]).AwaitBrowser([chrome]),
            "allow a default browser to start before treating a saved browser as missing");
        expect(ProjectLaunch.Supplies(chrome with {App="File Explorer"},explorer) &&
            ProjectLaunch.Supplies(chrome with {App="Windows Terminal"},terminal), "avoid duplicate catalogue launches");

        var start = ChromeProfiles.PageStartInfo("chrome.exe", "Profile 2", key, [home, docs], true);
        expect(start is {UseShellExecute:false} && start.ArgumentList.SequenceEqual(
            ["--profile-directory=Profile 2","--new-window",home.Value,docs.Value]), "group selected URLs as individual arguments");
        var existing = ChromeProfiles.PageStartInfo("chrome.exe","Profile 2",key,[home],false);
        expect(existing != null && existing.ArgumentList.SequenceEqual(["--profile-directory=Profile 2",home.Value]),
            "request tabs in an already-open profile");
        expect(ChromeProfiles.PageStartInfo("chrome.exe","Profile 2",key,[second],true) == null &&
            ChromeProfiles.PageStartInfo("chrome.exe","Profile 2",key,[normal],true) == null &&
            ChromeProfiles.PageStartInfo("chrome.exe","Profile 2",key,[home with {Value="--incognito"}],true) == null &&
            ChromeProfiles.PageStartInfo("chrome.exe","Guest Profile",key,[home],true) == null,
            "refuse mixed bindings, unsafe flags and invalid profiles");

        var singles = new List<WorkspaceTarget>();
        var browsers = new List<(string Key,WorkspaceTarget[] Pages)>();
        bool OpenOne(WorkspaceTarget target) { singles.Add(target); return true; }
        bool OpenGroup(string profile, WorkspaceTarget[] pages) { browsers.Add((profile,pages)); return true; }
        ProjectLaunch.Open(workspace,workspace.ProjectItems,true,OpenOne,OpenGroup);
        ProjectLaunch.Open(workspace,[],false,OpenOne,OpenGroup);
        ProjectLaunch.Open(old,[],false,OpenOne,OpenGroup);
        expect(singles.Count+browsers.Count==0,"private, unchecked and legacy workspaces never launch project items");
        foreach (var invalid in new[] { new[]{docs,docs}, new[]{home,home with { Value="https://elsewhere.invalid/" }} })
        {
            bool rejected = false;
            try { ProjectLaunch.Open(workspace,invalid,false,OpenOne,OpenGroup); }
            catch (InvalidDataException) { rejected=true; }
            expect(rejected && singles.Count+browsers.Count==0,"validate complete selection before any launches");
        }
        bool cancelled=false;
        try { ProjectLaunch.Open(workspace,[home],false,OpenOne,OpenGroup,new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled=true; }
        expect(cancelled && singles.Count+browsers.Count==0,"cancel before starting");
        var result = ProjectLaunch.Open(workspace,[home,terminal,second,docs],false,OpenOne,OpenGroup);
        expect(result.Complete && result.Sent.Length==4 && singles.SequenceEqual([terminal]) &&
            browsers.Count==2 && browsers[0].Key==key && browsers[0].Pages.SequenceEqual([home,docs]) &&
            browsers[1].Key==other && browsers[1].Pages.SequenceEqual([second]),"one call per profile and only approved items");
        var failure = ProjectLaunch.Open(workspace,workspace.ProjectItems,false,
            t => t==terminal ? throw new IOException("private location") : true, (profile,_)=>profile==other);
        expect(!failure.Complete && failure.Sent.Length==3 && failure.Sent.Contains(second) &&
            !failure.Sent.Contains(home) && !failure.Summary.Contains("private"),"failure isolation and no default profile fallback");
        expect(ProjectLaunch.Describe(workspace.ProjectItems)=="4 websites · 1 folder · 1 terminal","project counts");

        var profile = new Profile { PulseThreads = [chat] };
        var place = new StartPlace(Guid.NewGuid().ToString(), "Sample", folder, true, chat);
        expect(place.VisibleTo(profile) && !place.VisibleTo(new Profile()) &&
            !place.VisibleTo(profile with { PulsePrivate = true }), "project shortcuts respect the active thread selection");
        var data = new PulseSnapshot([new AgentEntry(chat,"Example","Active","Working",old.Saved)],old.Saved,null);
        var focus = new WorkspaceFocus();
        focus.Select(old);
        focus.RememberLayout();
        expect(focus.OnProject(only,profile,data)==chat && focus.Current==only, "items-only project activates linked agents");
        expect(focus.OnRestore(null,true,profile,data)==null && focus.Current==old,"project does not overwrite layout undo");
        expect(focus.OnRestore(workspace,false,profile,data)==null&&focus.Current==old,"failed launch cannot open a conversation");

        string path = Path.Combine(folder,WorkspaceStore.FileName);
        try
        {
            var store = new WorkspaceStore().Put(workspace);
            store.Save(folder);
            var saved = WorkspaceStore.Load(folder);
            expect(saved.Version == 2, "project items require a format that older builds cannot overwrite");
            var restored = saved.Items.Single();
            expect(restored.ProjectItems.SequenceEqual(workspace.ProjectItems) && restored.OpenThreadId==chat &&
                restored.Windows.SequenceEqual(workspace.Windows),"mixed project restores after restart");
            var replacement = restored with { Name="Sample renamed", Windows=[] };
            store.Put(replacement).Save(folder);
            var read = WorkspaceStore.Load(folder).Items.Single();
            expect(read.Windows.Length==0&&read.ProjectItems.SequenceEqual(workspace.ProjectItems),"items survive layout removal");
            saved.Put(old).Save(folder);
            expect(WorkspaceStore.Load(folder) is { Version: 1, Items: [{ ProjectItems.Length: 0 }] },
                "removing the last project item restores layout-only compatibility");
            File.WriteAllText(path, JsonSerializer.Serialize(new WorkspaceStore{Items=[old with{ProjectItems=[new("Run","custom.exe")]}]}));
            bool rejected=false;
            try { WorkspaceStore.Load(folder); } catch (InvalidDataException) { rejected=true; }
            expect(rejected && File.ReadAllText(path).Contains("custom.exe"),"preserve invalid snapshots without executing them");
        }
        finally { File.Delete(path); }
    }
}
