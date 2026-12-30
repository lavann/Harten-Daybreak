using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Daybreak;

internal static class ThreadExportChecks
{
    private sealed class OnProgress(Action<int> run) : IProgress<int>
    {
        public void Report(int value) => run(value);
    }

    internal static void Run(string root, Action<bool,string> check)
    {
        const string id = "00123456-0000-4000-8000-123456789012";
        const string stamp = "2026-10-01T14:23:06Z";
        const string picture = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
        string directory = Directory.CreateDirectory(Path.Combine(root,"export-tests")).FullName;
        string home = Path.Combine(directory,"source");
        string session = Path.Combine(Directory.CreateDirectory(Path.Combine(home,"sessions","2026","10")).FullName,
            $"rollout-example-{id}.jsonl");
        string Line(string type,object payload) => JsonSerializer.Serialize(new { type,payload,timestamp=stamp })+"\n";
        string Legacy(string role,string body,string phase="") =>
            Line("response_item",new {type="message",role,phase,content=new[]{new {type="text",text=body}}});
        string Event(object payload) => Line("event_msg",payload);
        string Complete(string type,string text,string uid,string phase="") => Event(new
        {
            type="item_completed",turn_id="first",
            item=new {type,phase,id=uid,content=new[]{new {type="Text",text}}}
        });
        string meta=Line("session_meta",new {id});
        string answer="<send_user_message_question_reply>\n"+
            JsonSerializer.Serialize(new[]{new{questionItemId="OMIT",question="Which colour?",answer="Gold"}})+
            "\n</send_user_message_question_reply>";
        string sample=meta+Event(new {type="task_started",turn_id="first"})+
            Legacy("developer","OMIT")+Legacy("system","OMIT")+Legacy("user","# AGENTS.md instructions for OMIT")+
            Event(new{type="user_message",message="old duplicate OMIT"})+
            Event(new {type="item_completed",turn_id="first",item=new { type="UserMessage",id="u",
                content=new object[]{new{type="text",text="Hello Δ"},new{type="image",image_url=picture},
                    new{type="image",image_url="file:///OMIT"},new{type="image",image_url="data:image/svg+xml;base64,OMIT"}}}})+
            Line("response_item",new {type="function_call_output",output=new string('x',160000)+"OMIT"})+
            Complete("Reasoning","OMIT","r")+Complete("AgentMessage","OMIT","other","analysis")+
            Complete("AgentMessage","Checking","p","commentary")+Complete("AgentMessage","Checking","p","commentary")+
            Legacy("assistant","OMIT","final_answer")+Complete("UserMessage",answer,"answer")+
            Complete("AgentMessage","**Done**\n\n\u0060\u0060\u0060cs\nif (x < 1) { }\n\u0060\u0060\u0060\n<script>unsafe</script>\n![track](https://invalid.example/image)\n[bad](javascript:alert)\n[good](https://example.org)","a","final_answer")+
            Event(new {type="task_started",turn_id="second"})+
            Event(new {type="user_message",message="Next question"})+Event(new {type="agent_message",message="Second reply"})+
            Event(new {type="task_started",turn_id="third"})+Legacy("user","<environment_context>OMIT")+
            Legacy("user","Final user message")+Legacy("assistant","Final result","final_answer");
        File.WriteAllText(session,sample+"{\"type\":\"event_msg\",");
        string html=Path.Combine(directory,"text.html"), md=Path.Combine(directory,"text.md");
        ExportSummary Save(ThreadFormat format,string target,CancellationToken token=default,IProgress<int>? progress=null) =>
            ThreadExport.Save(id,"Test <script>",format,target,token,progress,home);
        var result=Save(ThreadFormat.Html,html);
        string h=File.ReadAllText(html);
        check(result is {Messages:8, Pictures:1,OmittedPictures:2,SkippedRecords:1} &&
            h.Split("<article ").Length==9 && !h.Contains("OMIT"),"only visible messages, no duplicate events, bound attachments");
        check(!h.Contains("<script>") && !h.Contains("href=\"javascript:") && h.Contains("href=\"https://example.org/\"") &&
            h.Contains("default-src 'none'") && !h.Contains("src=\"https:") && h.Contains(picture),
            "self-contained reader escapes markup and cannot load linked images");
        check(h.Contains("Which colour?") && h.Contains("Gold") && h.Contains("14:23:06 UTC") &&
            h.Contains("class=\"update\"") && h.Contains("Final result") && h.Contains("<pre><code>"),"timestamps, answers, progress and code");
        Save(ThreadFormat.Markdown,md);
        string m=File.ReadAllText(md);
        check(m.Contains("Hello Δ") && m.Contains("Next question") && m.Contains("if (x < 1)") &&
            !m.Contains("OMIT") && !m.Contains("base64") && !m.Contains("<script>") &&
            m.IndexOf("Checking",StringComparison.Ordinal)<m.IndexOf("Second reply",StringComparison.Ordinal),
            "readable chronological UTF-8 Markdown");
        check(ThreadExport.Suggest("a|b:*? \\\\c",id,ThreadFormat.Markdown)=="Codex-a-b-c-00123456.md","portable filename");
        bool Reject(Action act)
        {
            try { act(); return false; }
            catch(ExportProblem) { return true; }
        }
        check(Reject(()=>Save(ThreadFormat.Html,html)) && File.ReadAllText(html)==h,"never overwrite an existing file");
        check(Reject(()=>Save(ThreadFormat.Html,Path.Combine(home,"test.html"))) &&
            Reject(()=>Save(ThreadFormat.Html,Path.Combine(directory,"wrong.exe"))) &&
            Reject(()=>ThreadExport.Save("local:feed","Feed",ThreadFormat.Html,html,default,null,home)),
            "protect storage, file extension and source boundary");
        var blocked=Path.Combine(directory,"blocked.md");
        File.WriteAllText(session,Line("session_meta",new {id=Guid.NewGuid()})+Legacy("user","OMIT"));
        check(Reject(()=>Save(ThreadFormat.Markdown,blocked)) && !File.Exists(blocked),"reject mismatched session identity");
        File.WriteAllText(session,Line("session_meta",new {id,thread_source="guardian_review"})+Legacy("user","OMIT"));
        check(Reject(()=>Save(ThreadFormat.Markdown,blocked)) && !File.Exists(blocked),"do not expose automatic reviews");
        File.WriteAllText(session,meta+Legacy("developer","OMIT"));
        check(Reject(()=>Save(ThreadFormat.Markdown,blocked)) && !File.Exists(blocked),"no empty or synthetic-only exports");
        File.WriteAllText(session,sample);
        using var stop=new CancellationTokenSource();
        bool cancelled=false;
        try { Save(ThreadFormat.Markdown,blocked,stop.Token,new OnProgress(p=>{ if (p>75) stop.Cancel(); })); }
        catch (OperationCanceledException) { cancelled=true; }
        check(cancelled && !File.Exists(blocked) && !Directory.EnumerateFiles(directory,"*.tmp").Any(),"cancel cleans staging");
        bool appended=false;
        Save(ThreadFormat.Markdown,blocked,default,new OnProgress(_ =>
        {
            if (appended) return;
            appended=true;
            File.AppendAllText(session,Legacy("assistant","AFTER SNAPSHOT","final_answer"));
        }));
        check(appended && !File.ReadAllText(blocked).Contains("AFTER SNAPSHOT"),"live append excluded from snapshot");
        foreach (string file in new[]{html,md,blocked,session}) File.Delete(file);
        Directory.Delete(Path.Combine(home,"sessions","2026","10"));
        Directory.Delete(Path.Combine(home,"sessions","2026"));
        Directory.Delete(Path.Combine(home,"sessions"));
        Directory.Delete(home);
        Directory.Delete(directory);
    }
}
