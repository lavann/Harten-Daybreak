using System;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class BriefingHistoryChecks
{
    internal static void Run(Action<bool,string> expect)
    {
        const string agent = "11111111-1111-4111-8111-111111111111";
        const string editor = "vscode:all", other = "local:studio", unselected = "claude:other";
        string[] ids = [agent,editor,other];
        var now = DateTimeOffset.UtcNow.AddHours(-2);
        DateTimeOffset At(int second) => now.AddSeconds(second);
        AgentEntry Event(string id,string status,int second) =>
            new(id,"Fictional project",status,"Confidential draft",At(second).ToOffset(TimeSpan.FromHours(3)));
        AgentEntry Done(string id,int second) => Event(id,"Idle",second) with { Completed = true };

        var session = new BriefingHistory(null);
        session.Configure(ids,false);
        session.Observe(new([Event(agent,"Stale",1), Event(editor,"Idle",2), Event(other,"Unknown",2),
            Event(agent,"Error",3), Event(other,"Waiting",0) with { Updated = null },
            Done(agent,-604800), Done(unselected,1), Event("invalid","Active",1)],At(2),null)
            { Recent = [Done(other,0), Done("vscode:other",1)] });
        expect(session.Entries.Count == 0,"ignore stale, idle, unavailable, expired, future, missing and unsolicited data");
        var burst = new PulseSnapshot([Done(agent,2), Event(editor,"Active",5), Event(other,"Waiting",1)],At(6),null)
        {
            Recent = [Event(editor,"Active",5), Done(editor,4), Done(editor,4), Event(editor,"Error",3)]
        };
        session.Observe(burst);
        expect(session.Entries.Select(e => e.State).SequenceEqual(["Active","Completed","Error","Completed","Waiting"]) &&
            session.Entries.All(e => e.At.Offset == TimeSpan.Zero),"briefing records actual provider times and deduplicates VS Code bursts");
        session.Observe(burst with { Checked = At(7) });
        session.Observe(new([Done(agent,1)],At(8),null));
        session.Observe(new([Event(other,"Active",5)],At(5),null));
        expect(session.Entries.Count == 5 && session.Since == null,"repeated and older samples never replay or advance the checkpoint");
        expect(!session.Mark(At(9)) && session.Mark(At(7)) && !session.Mark(At(6)) && session.Since == At(7),
            "only mark through an observed point and never regress silently");
        session.Configure([agent],false);
        expect(session.Entries.Single().Id == agent && session.Reset() && session.Entries.Count == 1 && session.Since == null,
            "deselection removes unrelated history and checkpoint reset keeps progress");
        session.Configure(ids,false);
        session.Observe(new([Done(agent,600)],At(600),null)
            { Recent = Enumerable.Range(0,512).Select(i => Done(editor,i)).ToArray() });
        expect(session.Entries.Count == BriefingHistory.Limit && session.Entries[^1].At == At(2),
            "the newest 512 observed records win across providers");
        session.Observe(new([],At(600).AddDays(7).AddSeconds(1),null));
        expect(session.Entries.Count == 0,"age out history after seven days even without new events");

        string folder = Directory.CreateTempSubdirectory("DaybreakBriefing-").FullName;
        string path = Path.Combine(folder,BriefingHistory.FileName);
        try
        {
            var disk = new BriefingHistory(folder);
            disk.Configure(ids,true);
            disk.Observe(burst);
            expect(!File.Exists(path) && !disk.Mark(At(6)) && !disk.Reset(),"private startup does not write history");
            disk.Configure(ids,false);
            disk.Observe(burst);
            expect(disk.Mark(At(6)) && disk.Error == null,"save a local checkpoint");
            var restart = new BriefingHistory(folder);
            restart.Configure(ids,false);
            expect(restart.Entries.SequenceEqual(disk.Entries) && restart.Since == At(6),"briefing survives restart");
            restart.Observe(burst with { Checked = At(9), Agents = [Event(agent,"Active",9)] });
            string original = File.ReadAllText(path);
            expect(!original.Contains("Fictional") && !original.Contains("Confidential") &&
                !original.Contains(unselected),"no names, messages or unselected identifiers on disk");
            restart.Observe(burst with { Checked = At(10), Agents = [Event(agent,"Active",10)] });
            restart.Configure(ids.Reverse(),false);
            expect(restart.Entries[0].At == At(10) && File.ReadAllText(path)==original,
                "coalesce active heartbeats even while VS Code repeats prior completions");
            restart.Observe(new([Done(agent,11)],At(11),"Unavailable"));
            expect(!restart.Mark(At(11)) && restart.Entries[0].At == At(10),
                "a failed refresh cannot update a checkpoint or invent a completion");
            restart.Configure(ids,true);
            restart.Observe(new([Done(other,11)],At(11),null));
            expect(restart.Entries.Count == 0 && restart.Since == null && !restart.Mark(At(10)) &&
                !restart.Reset() && File.ReadAllText(path)==original,"privacy hides entries and freezes the stored checkpoint");
            var pruned = new BriefingHistory(folder);
            pruned.Configure([agent],false);
            expect(pruned.Entries.Count == 2 && pruned.Reset() && !File.ReadAllText(path).Contains(editor),
                "prune disconnected sources on reload");
            var again = new BriefingHistory(folder);
            again.Configure(ids,false);
            expect(again.Since == null && again.Entries.SequenceEqual(pruned.Entries),
                "restored selection cannot resurrect removed entries");
            string current = File.ReadAllText(path);
            expect(!disk.Reset() && disk.Error != null && disk.Since == At(6) && File.ReadAllText(path)==current,
                "a competing update keeps the newer file and rejects the stale checkpoint write");
            foreach (string malformed in new[] { "bad data", """{"Version":1,"Since":null,"Entries":[null]}""",
                """{"Version":1,"Since":null,"Entries":[{"Id":"local:studio","State":"Unknown","At":"2026-01-01T12:00:00Z"}]}""",
                """{"Version":1,"Since":null,"Entries":[],"extra":"text"}""",new string(' ',131073) })
            {
                File.WriteAllText(path,malformed);
                var blocked = new BriefingHistory(folder);
                blocked.Configure(ids,false);
                blocked.Observe(burst);
                expect(blocked.Error != null && !blocked.Mark(At(6)) && File.ReadAllText(path)==malformed,
                    "malformed or oversized history is preserved");
            }
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(folder);
        }
    }
}
