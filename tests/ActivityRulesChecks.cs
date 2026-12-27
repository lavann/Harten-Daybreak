using System;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class ActivityRulesChecks
{
    internal static void Run(string folder, Action<bool,string> expect)
    {
        const string codex = "b0000000-0000-4000-8000-000000000001";
        const string local = "local:studio";
        const string claude = "claude:design";
        const string code = "vscode:build";
        DateTimeOffset At(int n) => DateTimeOffset.UnixEpoch.AddSeconds(n);
        AgentEntry Row(string id, string state, int n) => new(id, "Confidential title", state, "Confidential text", At(n));
        PulseSnapshot Scan(int n, params AgentEntry[] rows) => new(rows, At(n), null);
        bool Refused(Action change)
        {
            try { change(); }
            catch (Exception ex) when (ActivityRules.Expected(ex)) { return true; }
            return false;
        }

        var rules = new ActivityRules(null);
        var active = ActivityRule.Create("*","Active",null);
        var wait = ActivityRule.Create("claude","Waiting","controls");
        var complete = ActivityRule.Create(code,"Completed","bookmark");
        var error = ActivityRule.Create("local","Error","performance");
        var question = ActivityRule.Create("codex","Question","tasks");
        var stale = ActivityRule.Create("*","Stale","daybreak-files");
        foreach (var rule in new[] { active,wait,complete,error,question,stale }) rules.Put(rule);
        var first = Scan(1,Row(codex,"Active",1),Row(local,"Idle",1),Row(claude,"Waiting",1),Row(code,"Active",1));
        expect(rules.Evaluate(first,false).Count == 0, "loading selections establishes a quiet baseline");
        var second = Scan(2,Row(codex,"Active",2),Row(local,"Error",2),Row(claude,"Active",2),
            Row(code,"Idle",2) with { Completed=true });
        var matches = rules.Evaluate(second,false);
        expect(matches.Count == 3 && matches.Single(m => m.AgentId == code).Action == "bookmark" &&
            matches.Single(m => m.AgentId == claude).Action == null &&
            matches.Single(m => m.AgentId == local).Action == "performance", "provider and single-agent rule scopes");
        expect(matches.All(m => !m.Message.Contains("Confidential") && !m.Title.Contains("Confidential") &&
            rules.IsCurrent(m)), "bound suggestions use safe generated text");
        expect(rules.Evaluate(second,false).Count == 0 && rules.Evaluate(first,false).Count == 0 &&
            rules.Evaluate(second with { Checked=At(3) },false).Count == 0, "polling and replay stay quiet");
        var pending = Row(codex,"Active",4) with { Questions=[new("pending",At(4),"secret question")] };
        matches = rules.Evaluate(Scan(4,pending,Row(claude,"Waiting",4),Row(local,"Waiting",4),
            Row(code,"Idle",4) with { Completed=true }),false);
        expect(matches.Count == 3 && matches.Single(m => m.AgentId == codex).Trigger == "Question" &&
            matches.Single(m => m.AgentId == claude).RuleId == wait.Id &&
            matches.Single(m => m.AgentId == code).RuleId == complete.Id,
            "open question during work, provider waiting and a second report");
        var previous = matches.Single(m => m.AgentId == claude);
        expect(!rules.IsCurrent(previous with { Action = "files" }) &&
            !rules.IsCurrent(previous with { AgentId = code }), "reject altered targets and actions");
        expect(rules.Evaluate(Scan(5,pending,Row(claude,"Waiting",5)),false).Count == 0,
            "heartbeat changes do not repeat open questions or status");
        expect(rules.Evaluate(Scan(6,pending,Row(claude,"Stale",5)),false).Single().Trigger == "Stale",
            "staleness may advance without a newer agent update");
        expect(rules.Evaluate(Scan(7,pending,Row(claude,"Waiting",4)),false).Count == 0,
            "old source timestamps never roll back to a prior state");
        rules.Put(wait with { Enabled=false });
        expect(!rules.IsCurrent(previous) && rules.Evaluate(Scan(8,Row(claude,"Waiting",8)),false).Count==0,
            "disabling invalidates pending suggestions");
        rules.Put(wait);
        expect(rules.Evaluate(Scan(9,Row(claude,"Waiting",9)),false).Count==0, "no replay on enable");
        rules.SetPaused(true);
        expect(rules.Evaluate(Scan(10,Row(claude,"Active",10)),false).Count==0,"pause suppresses evaluation");
        rules.SetPaused(false);
        expect(rules.Evaluate(Scan(11,Row(claude,"Waiting",11)),false).Count==0,"resume baselines current rows");
        var match = rules.Evaluate(Scan(12,Row(claude,"Active",12)),false).Single();
        expect(rules.Evaluate(Scan(13,Row(claude,"Waiting",13)),true).Count==0 && !rules.IsCurrent(match) &&
            rules.Evaluate(Scan(14,Row(claude,"Waiting",14)),false).Count==0,"privacy drops outstanding actions and suppresses replay");
        expect(rules.Evaluate(Scan(15,Row(claude,"Unknown",15)),false).Count==0 &&
            rules.Evaluate(Scan(16,Row(claude,"Active",16)),false).Count==0 &&
            rules.Evaluate(Scan(17,Row(claude,"Waiting",500)),false).Count==0,"unavailable and future records are quiet");
        expect(rules.Evaluate(Scan(18,Row("Invalid ID","Active",18),Row(codex,"Idle",18) with
            { QuestionCheckIncomplete = true }),false).Count==0 &&
            rules.Evaluate(Scan(19,pending with { Updated=At(19), Status="Idle" }),false).Count==0,
            "incomplete question discovery is not a new request");
        rules.Reset();
        expect(rules.Evaluate(Scan(20,pending),false).Count == 0,"explicit reset suppresses historical data");
        var multiple = pending with { Updated=At(21), Questions=[new("b",At(21),"B"),new("c",At(21),"C"),new("a",At(20),"A")] };
        expect(rules.Evaluate(Scan(21,multiple),false).Count == 2,
            "coalesce question batches but retain distinct requests between observations");
        expect(rules.Evaluate(Scan(22,multiple with { Questions=[] }),false).Count==0 &&
            rules.Evaluate(Scan(23,multiple),false).Count==0,"reappearing questions are not a new request");
        rules.Evaluate(Scan(24,multiple with { Status="Stale" }),false);
        expect(rules.Evaluate(Scan(25,multiple),false).Count==0,"no replay when an agent flips back at an identical timestamp");
        expect(Refused(() => rules.Put(active with { Trigger="Launch" })) &&
            Refused(() => rules.Put(active with { Action=@"C:\example.exe" })) &&
            Refused(() => rules.Put(active with { Source="outside*" })) &&
            Refused(() => rules.Put(ActivityRule.Create("*","Active",null))), "allowlisted fields and no duplicate rules");
        var capped = new ActivityRules(null);
        for (int i=0;i<ActivityRules.Limit;i++) capped.Put(ActivityRule.Create("local:s"+i,"Active",null));
        expect(Refused(() => capped.Put(wait)) && capped.Rules.Count==ActivityRules.Limit,"bound the number of rules");

        string home=Path.Combine(folder,"automation-fixture");
        string path=Path.Combine(home,ActivityRules.FileName);
        var saved = new ActivityRules(home);
        var competing = new ActivityRules(home);
        try
        {
            expect(saved.Rules.Count == 0 && !Directory.Exists(home), "opening the editor never creates a profile");
            saved.Put(complete);
            saved.Put(wait);
            saved.Remove(wait.Id);
            saved.SetPaused(true);
            var loaded = new ActivityRules(home);
            expect(loaded.Error == null && loaded.Paused && loaded.Rules.Single() == complete,
                "write, edit, pause and remove survive restart");
            expect(!File.ReadAllText(path).Contains("Confidential") && Refused(() => competing.Put(wait)),
                "save only rule settings and detect competing updates");
            foreach (string bad in new[] { """{"Version":1,"Paused":false,"Rules":[null]}""",
                """{"Version":1,"Paused":false,"Rules":[],"command":"run"}""",
                """{"Version":1,"Paused":false,"Rules":null}""", "bad data", new string(' ',32769) })
            {
                File.WriteAllText(path,bad);
                var blocked = new ActivityRules(home);
                expect(blocked.Error != null && blocked.Rules.Count==0 && Refused(() => blocked.Put(active)) &&
                    File.ReadAllText(path)==bad, "invalid or oversized configuration stays untouched");
            }
        }
        finally
        {
            File.Delete(path);
            if (Directory.Exists(home)) Directory.Delete(home);
        }
    }
}
