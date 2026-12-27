using System;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class AttentionChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        var time = new DateTimeOffset(2030, 1, 10, 10, 0, 0, TimeSpan.Zero);
        AgentEntry Row(int n, string status, int minutes = 0) =>
            new($"local:sample-{n}", $"Synthetic {n}", status, "Fictional confidential update", time.AddMinutes(-minutes));
        var decision = Row(1, "Waiting", 5);
        var error = Row(2, "Error", 15);
        var review = Row(3, "Idle", 40) with { Completed = true };
        var stale = Row(4, "Stale", 90) with { PendingInput = true };
        var all = new PulseSnapshot([
            Row(10,"Active"), review, error, Row(5,"Idle"), stale, decision, Row(6,"Stale",50),
            Row(7,"Unknown"), Row(8,"Idle",1441) with { Completed = true },
            Row(9,"Idle",-5) with { Completed = true }, Row(11,"Error") with { Updated = null }
        ], time, null);
        var profile = new Profile { PulseThreads = all.Agents.Select(a => a.Id).ToArray() };
        var centre = profile with { CommandCentre = true };
        var privacy = profile with { PulsePrivate = true };
        string path = Path.Combine(folder, AttentionInbox.FileName);
        try
        {
            var inbox = new AttentionInbox(folder);
            var list = inbox.Build(all, profile);
            expect(list.Items.Select(i=>i.Agent.Id).SequenceEqual([decision.Id,stale.Id,error.Id,review.Id]),
                "decisions, errors then actual recent reports with newest of each first");
            expect(list.Items[1].Label == "Check request" && list.Decisions==2 && list.Errors==1 && list.Reviews==1,
                "distinguish older requests");
            expect(list.Unavailable == 2 && !list.CanUndo, "report unconfirmed agents separately");
            expect(!File.Exists(path), "reading activity stores nothing");
            expect(inbox.Build(all,profile with { PulseThreads = [review.Id] }).Items is [{ Kind:"Review" }],
                "restrict attention to selected agents");
            expect(inbox.Build(all,new Profile()).Items.Count == 0, "disabled profile has no attention");
            var hidden = inbox.Build(all,privacy);
            expect(hidden.Items.Count == list.Items.Count && hidden.Items.All(i => i.Agent.Name == "" && i.Agent.Summary == ""),
                "redact names and reports at the attention boundary");
            expect(!inbox.Mark(list,list.Items[0],false) && !inbox.Mark(list,list.Items[1],false),
                "decisions cannot be acknowledged");
            expect(!inbox.Mark(list,list.Items[2],true) && !File.Exists(path),"private view cannot acknowledge");
            expect(inbox.Mark(list,list.Items[3],false), "mark report reviewed");
            expect(!File.ReadAllText(path).Contains("confidential") && !File.ReadAllText(path).Contains("Synthetic"),
                "no titles or summaries in review receipts");
            expect(inbox.Build(all,profile) is { Reviews: 0, CanUndo: true, Errors: 1 },
                "review suppresses only the chosen report");
            expect(new AttentionInbox(folder).Build(all,profile) is { Reviews: 0, CanUndo:false },
                "review persists across restarts");
            // Independent shell state must not read or replace desktop receipts.
            var desktopReceipts = File.ReadAllBytes(path);
            var shell = new AttentionInbox(null);
            var fresh = shell.Build(all,profile);
            expect(fresh.Reviews==1 && shell.Mark(fresh,fresh.Items.Single(i=>i.Kind=="Review"),false) &&
                shell.Build(all,profile).Reviews==0 && new AttentionInbox(null).Build(all,profile).Reviews==1,
                "shell reviews live for one session only");
            shell.Undo(false);
            expect(shell.Build(all,profile).Reviews==1 && desktopReceipts.SequenceEqual(File.ReadAllBytes(path)),
                "shell undo leaves the normal review journal untouched");
            const string chat = "00112233-4455-4677-8899-001122334455";
            var ask = new PulseSnapshot([new AgentEntry(chat,"Example","Active","Still working",time)
                { Questions = [new("sample",time.AddMinutes(-1),"Print size?",true)] }],time,null);
            var selection = new Profile { PulseThreads = [chat] };
            var question = shell.Build(ask,selection);
            expect(question.Decisions==1 && shell.AlreadyAnswered(question,question.Items[0],false) &&
                shell.Build(ask,selection).Decisions==0 && new AttentionInbox(null).Build(ask,selection).Decisions==1,
                "acknowledging a question in the shell is local to its temporary inbox");
            var cleared = shell.Build(ask,selection);
            expect(cleared.RestoreQuestion is string receipt &&
                !shell.RestoreAnswered(cleared,receipt,true) && shell.RestoreAnswered(cleared,receipt,false) &&
                shell.Build(ask,selection).Decisions==1 && desktopReceipts.SequenceEqual(File.ReadAllBytes(path)),
                "shell acknowledgements can be undone without touching the desktop");
            var newer = new PulseSnapshot([review with { Updated = time }], time, null);
            expect(inbox.Build(newer,profile).Reviews==1, "new completion resurfaces");
            expect(!inbox.Mark(inbox.Build(newer,profile),list.Items[3],false), "stale click cannot clear new report");
            inbox.Undo(true);
            expect(inbox.Build(all,privacy) is { Reviews: 0, CanUndo:false }, "private display disables undo");
            inbox.Undo(false);
            expect(inbox.Build(all,profile) is { Reviews: 1, CanUndo:false }, "undo returns the reviewed item");
            expect(inbox.Mark(list,list.Items[2],false) && inbox.Build(all,profile).Errors==0, "acknowledge an error");
            expect(inbox.Build(new([error with { Status = "Waiting" }], time,null),profile).Decisions==1,
                "a review never suppresses a decision");
            expect(inbox.Build(all with { Error="Sensitive message" }, privacy).Error is not (null or "Sensitive message"),
                "provider failures never leak error details");
            expect(!new Profile().ShowAgentTile(1) && profile.ShowAgentTile(0), "Classic follows Pulse selection");
            expect(centre.ShowAgentTile(0) && centre.ShowAgentTile(2), "Command Centre keeps My Attention visible at zero");
            var onDemand = centre with { AttentionWidget = "WhenNeeded" };
            expect(!onDemand.ShowAgentTile(0) && onDemand.ShowAgentTile(1), "optional on-demand attention tile");
            var off = centre with { AttentionWidget = "Off" };
            off.Save(folder);
            expect(!Profile.Load(folder).ShowAgentTile(8) && (off with { CommandCentre = false }).ShowAgentTile(0),
                "sidebar-only preference persists, Classic still has Pulse");
            expect(StartIndex.Core(profile,all,new StartLibrary()).Any(x => x.Key=="cmd:attention" && x.Kind=="Tools"),
                "attention is searchable from Start");
            File.WriteAllText(path,"broken");
            inbox = new AttentionInbox(folder);
            expect(inbox.Build(all,profile) is { Error:not null, Errors:1, Reviews:1 }, "damaged history does not hide work");
            bool protectedFile = false;
            try { inbox.Mark(list,list.Items[3],false); }
            catch (InvalidDataException) { protectedFile = true; }
            expect(protectedFile && File.ReadAllText(path)=="broken", "damaged history is preserved");
        }
        finally { File.Delete(path); }
    }
}
