using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal static class ClaudeCodeChecks
{
    private const string First = "8b1a44ca-0e5d-4a42-ba6f-bd9203c67de0";
    private const string Second = "62d91cf7-ead2-4ca6-ad34-b35f886598c5";
    private static readonly DateTimeOffset Now = new(2030,10,14,8,21,0,TimeSpan.Zero);

    internal static void Run(string folder, Action<bool,string> expect)
    {
        string home = Path.Join(folder,"claude-fixture");
        var provider = new ClaudeCodeProvider(home);
        var sources = new AgentProviders([provider]);
        AgentEntry Read(string id = "latest", bool privacy = false, int minutes = 0) =>
            sources.Read(["claude:" + id],privacy,Now.AddMinutes(minutes)).Agents.Single();

        expect(sources.Choices() is [{ Id:"claude:latest",Name:"Claude Code · Latest session" }] &&
            Read() is { Status:"Unknown",CanOpen:false } && !Directory.Exists(home),
            "Claude latest is selectable before installation and discovery never creates files");
        foreach (string path in new[]{@"\\example.invalid\share","relative", @"C:\..\invalid",@"\\?\C:\x",@"C:\x:alt"})
            expect(new ClaudeCodeProvider(path).Choices() is [{ Id:"latest" }], "reject remote and ambiguous Claude homes");
        string projects = Path.Join(home,"projects");
        string project = Path.Join(projects,"C--Samples-Album");
        string children = Path.Join(project,First,"subagents");
        Directory.CreateDirectory(children);
        string one = Path.Join(project,First+".jsonl");
        string two = Path.Join(project,Second+".jsonl");
        string child = Path.Join(children,Second+".jsonl");
        string export = Path.Join(home,ClaudeCodeProvider.Export);
        string invalid = Path.Join(project,"not-a-session.jsonl");
        static void Write(string path,string json,int age = 0)
        {
            File.WriteAllText(path,json+"\n");
            File.SetLastWriteTimeUtc(path,Now.AddMinutes(-age).UtcDateTime);
        }
        static string Record(string type, object message, string id=First,int age=0, bool side=false,
            bool fail=false,string subtype="") => JsonSerializer.Serialize(new
            {
                type,sessionId=id,timestamp=Now.AddMinutes(-age),isSidechain=side,isApiErrorMessage=fail,subtype,message
            });
        static string Status(string state,string status="idle",string waitingFor="",string id=First) =>
            JsonSerializer.Serialize(new[] { new { sessionId=id,kind="background",state,status,waitingFor,
                name="Sensitive account code",cwd=@"C:\Private\Project",startedAt=Now.AddHours(-1).ToUnixTimeMilliseconds() } });
        try
        {
            Write(child,Record("user","Sensitive", Second));
            Write(invalid,Record("user","Sensitive"));
            Write(one,Record("user",new { content="Sensitive prompt" },age:4),4);
            var choices=sources.Choices();
            expect(choices.Count==2 && choices.Any(x => x.Id=="claude:"+First) &&
                choices.All(x=> !x.Name.Contains("Sensitive") && !x.Name.Contains("Album")),
                "Claude discovery lists top-level UUID sessions without project, path, prompt or subagent text");
            expect(Read() is { Id:"claude:latest",Status:"Active",CanOpen:false,Completed:false } &&
                Read(First) is { Status:"Active",Questions.Count:0 } && !Read().Summary.Contains("Sensitive"),
                "selected Claude turns use qualified read-only IDs and generic summaries");
            expect(Read(minutes:8) is {Status:"Stale",PendingInput:false}, "older activity becomes stale without a new write");
            Write(two,Record("assistant",new {stop_reason="end_turn",content="Sensitive body"},Second,1),1);
            expect(Read() is { Status:"Idle",Completed:true } && Read().Name.Contains(Second[..8]) &&
                Read(First).Status=="Active","latest follows recent files and a fixed session does not");
            expect(Read(Second,privacy:true) is {Name:"",Summary:"",Completed:true}, "private Claude counts suppress names and messages");
            Write(one,Record("assistant",new {stop_reason="tool_use",content= new[]{new
            {type="tool_use", name="AskUserQuestion",input="Sensitive question"} }},age:2),2);
            var question=Read(First);
            expect(question is {Status:"Waiting",PendingInput:true,QuestionSignal:false,Questions.Count:0} &&
                !question.Summary.Contains("Sensitive"), "Claude questions stay in Claude without a Codex reply link");
            expect(Read(First,minutes:9) is {Status:"Stale",PendingInput:true}, "a stale question remains a check request");
            Write(one,Record("user",new {content="Tool completed."},age:1) + "\n" +
                Record("assistant",new {stop_reason="end_turn"},side:true),1);
            expect(Read(First) is { Status:"Active",PendingInput:false }, "ignore sidechain completions after a main tool result");
            Write(one,Record("assistant",new {stop_reason="tool_use",content="Please approve?"}));
            expect(Read(First) is { Status:"Active",PendingInput:false }, "ordinary tool calls never imply a permission prompt");
            Write(one,Record("assistant","Sensitive details",fail:true));
            expect(Read(First) is { Status:"Error",Completed:false } && !Read(First).Summary.Contains("Sensitive"),
                "explicit API failures only return structural labels");
            Write(one,Record("assistant","Sensitive",fail:true)+"\n"+Record("system","",subtype:"turn_duration"));
            expect(Read(First).Status=="Error","duration does not disguise the preceding API error");
            Write(one,Record("assistant",new {stop_reason="end_turn"})+"\n"+Record("system","",subtype:"turn_duration"));
            expect(Read(First).Completed,"duration retains the explicit turn completion");
            Write(one,Record("system","",subtype:"turn_duration"));
            expect(Read(First) is { Status:"Idle",Completed:false },"turn duration alone makes no success claim");
            Write(one,Record("assistant",new {stop_reason="end_turn"},age:-10),-10);
            expect(Read(First) is {Status:"Unknown", Completed:false},"reject future event times");
            Write(one,Record("assistant",new {stop_reason="end_turn"},id:Second));
            expect(Read(First) is {Status:"Unknown", Completed:false},"session mismatch cannot become a completion");
            Write(one,Record("assistant",new {stop_reason="end_turn"}) + "\n{\"type\":\"assistant\"");
            expect(Read(First) is {Status:"Unknown",Completed:false},"do not revive an old completion under a torn append");
            Write(one,new string('x',180000)+"\n"+Record("result","Sensitive body",subtype:"success",age:3),3);
            expect(Read(First) is { Status:"Idle",Completed:true }, "read the last complete event of a large transcript");
            Write(export,Status("blocked","waiting","permission prompt"));
            expect(Read(First) is { Status:"Waiting",PendingInput:true,Summary:"Approval requested in Claude Code." } &&
                Read(First,true) is {Name:"",Summary:"",PendingInput:true}, "official status export supplies approval and privacy");
            Write(export,Status("failed"));
            expect(Read(First) is {Status:"Error",Completed:false},"Claude failure signals");
            Write(export,Status("done"));
            var done=Read(First);
            Write(export,Status("done"),-1);
            expect(done is {Status:"Idle",Completed:true} && Read(First,minutes:1).Updated==done.Updated,
                "unchanged task exports keep stable completion timestamps");
            Write(export,Status("working","busy"));
            expect(Read(First) is {Status:"Active",Completed:false} && Read(First,minutes:11).Status=="Stale",
                "exported activity expires without continued updates");
            Write(export,Status("stopped"));
            expect(Read(First) is {Status:"Idle",Completed:false},"stopped does not mark success");
            Write(export,Status("failed"),9);
            expect(Read(First).Completed,"newer transcript supersedes a stale export");
            Write(export,new string('x',270000));
            expect(Read(First).Completed,"oversize export does not shadow the selected transcript");
            Write(export,"["+Status("failed")[1..^1]+","+Status("done")[1..^1]+"]");
            expect(Read(First).Completed,"conflicting rows invalidate the status export");
            Write(export,"["+Status("working")[1..^1]+","+Status("working",id:Second)[1..^1]+"]");
            expect(Read().Name.Contains(Second[..8]),"same export uses latest transcript to break a tie");
            Write(export,"{]");
            expect(Read(First).Completed,"damaged export does not hide a usable transcript");
            File.Delete(export);
            File.Delete(one);
            expect(Read(First) is {Status:"Unknown",Completed:false} && Read().Name.Contains(Second[..8]),
                "missing session cannot reuse cached evidence");
            File.SetAttributes(two, FileAttributes.Hidden);
            expect(Read(Second).Status=="Unknown", "skip hidden session traces");
            File.SetAttributes(two, FileAttributes.Normal);
            Write(export,Status("working",id:First));
            expect(Read(First).Status=="Active" && !sources.Choices().Any(x=>x.Name.Contains("Sensitive")),
                "status snapshots also cover background sessions without a transcript");
            string original=File.ReadAllText(export);
            var same = FileOperations.Pick(export);
            File.Delete(export);
            File.WriteAllText(export,original);
            File.SetLastWriteTimeUtc(export,same.ModifiedUtc);
            bool refused=false;
            try { FileOperations.ClaudeData(same,complete:true); }
            catch (InvalidOperationException) { refused=true; }
            expect(refused,"do not accept a replaced snapshot with identical size and modified time");
        }
        finally
        {
            foreach (var file in new[]{one,two,child,export,invalid}) File.Delete(file);
            foreach (var directory in new[]{children,Path.Join(project,First),project,projects,home}) Directory.Delete(directory);
        }
    }
}
