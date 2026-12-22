using System;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class ProjectSourceChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        string id = Guid.NewGuid().ToString("D"), thread = Guid.NewGuid().ToString("D");
        var profile = new Profile { PulseThreads = [thread] };
        var item = new Workspace(id, "Studio", DateTimeOffset.UtcNow, [])
        {
            WorkProfileId = WorkProfile.Defaults[0].Id,
            AgentIds = [thread],
            ProjectItems = [new(WorkspaceTarget.Web, "https://example.test/"),
                new(WorkspaceTarget.Folder, @"C:\Sample\Docs"), new(WorkspaceTarget.Terminal, @"C:\Sample\Code")]
        };
        var other = item with { Id = Guid.NewGuid().ToString("D"), Name = "Other" };
        var store = new WorkspaceStore().Put(item).Put(other);
        var place = new StartPlace(id, "Studio", @"C:\Sample\Root", true, thread);
        var start = new StartLibrary().Put(place).Put(place with { Id = Guid.NewGuid().ToString("D"), Project = false, ThreadId = null });
        var sources = ProjectSource.List(store, start, profile, id);
        expect(sources.Length == 3 && sources[0].Layout == item && sources[0].Linked?.Name == "Coding",
            "current workspace first with linked profile and no plain folders");
        expect(sources[0].Key != sources[2].Key && sources[0].JournalRoot("test") != sources[2].JournalRoot("test"),
            "workspace and Start folder with identical names and IDs keep separate journals");
        expect(sources[2].Agents.SequenceEqual(new[] {thread}) && sources[2].Place == place, "preserve explicit project thread");
        expect(ProjectSource.List(store, start, new Profile(), null).Length == 2 &&
            ProjectSource.List(store, start, profile with { PulsePrivate = true }, id).Length == 0,
            "private display and removed agent selection cannot leak projects");
        var journal = new ProjectJournal("test", [], [@"C:\Sample\docs", @"C:\Sample\Notes"]);
        expect(sources[0].Directories(journal).SequenceEqual(new[] { @"C:\Sample\docs", @"C:\Sample\Notes", @"C:\Sample\Code" }),
            "deduplicate local folders and never scan URLs");
        expect(sources[2].Directories(journal).Last() == place.Folder, "Start projects include their linked folder");
        expect(ProjectSource.Current(store, item with { AgentIds = [thread] }) == item &&
            ProjectSource.Current(store, item with { Name = "Changed" }) == null &&
            ProjectSource.Current(store, item with { AgentIds = [] }) == null &&
            ProjectSource.Current(store.Remove(id), item) == null, "reject stale or removed workspace actions");
        var now = DateTimeOffset.UtcNow;
        foreach (var name in new[] { "..\\file.txt", "folder/../file", @"C:\Elsewhere", @"\\network\demo", "abc:stream", "\"file" })
            expect(ProjectSource.ResolveFile(new ProjectFile(place.Folder, name, now), [place.Folder]) == null,
                "reject a file outside the project root");
        expect(StartIndex.Core(profile, new PulseSnapshot([], now, null), start).Any(e => e.Key == "cmd:project-centre"),
            "Project Centre appears in Tools");
    }
}
