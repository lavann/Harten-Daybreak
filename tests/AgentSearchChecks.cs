using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Daybreak;

internal static class AgentSearchChecks
{
    internal static void Run(string root,Action<bool,string> check)
    {
        string dir=Directory.CreateDirectory(Path.Combine(root,"chats")).FullName;
        string home=Directory.CreateDirectory(Path.Combine(dir,"home")).FullName;
        string sessions=Directory.CreateDirectory(Path.Combine(home,"sessions")).FullName;
        string archive=Directory.CreateDirectory(Path.Combine(home,"archived_sessions")).FullName;
        string storage=Path.Combine(dir,"cache");
        string cache=Path.Combine(storage,"agent-search");
        string a=Guid.NewGuid().ToString(),b=Guid.NewGuid().ToString(),c=Guid.NewGuid().ToString(),g=Guid.NewGuid().ToString();
        string FileAt(string id,string folder)=>Path.Combine(folder,"rollout-batch-"+id+".jsonl");
        string Json(object obj)=>JsonSerializer.Serialize(obj)+"\n";
        string Meta(string id,string kind="cli")=>Json(new {type="session_meta",payload=new{id,thread_source=kind,cwd=@"C:\Projects\Hills"}});
        string Event(object payload,int day=22)=>Json(new {type="event_msg",timestamp=$"2026-11-{day:D2}T12:00:00Z",payload});
        string Message(string type,string text,int day=22)=>Event(new{type="item_completed",
            item=new {type,id=Guid.NewGuid().ToString(),phase="final_answer",content=new[]{new{type="Text",text}}}},day);
        string Raw(string role,string text)=>Json(new {type="response_item",payload=new{type="message",role,
            content=new[]{new{type="text",text}}}});
        string titles=Path.Combine(home,"session_index.jsonl");
        File.WriteAllText(titles,Json(new{id=a,thread_name="Studio 1"})+Json(new{id=b,thread_name="Silver workshop"}));
        string basic=Meta(a)+Raw("developer","HiddenContent")+Raw("system","HiddenContent")+
            Event(new{type="task_started",turn_id="one"})+Raw("user","HiddenContent")+
            Event(new{type="user_message",message="HiddenContent"})+
            Message("UserMessage","I approved the Sweden VM for the café. Need a delivery process.")+
            Message("AgentMessage","Shipping an example Δ project.")+
            Message("Reasoning","HiddenContent")+Json(new{type="response_item",payload=new{type="function_call_output",output="HiddenContent"}});
        string first=FileAt(a,sessions),archived=FileAt(b,archive),child=FileAt(c,sessions),review=FileAt(g,sessions);
        File.WriteAllText(first,basic);
        File.WriteAllText(archived,Meta(b)+Event(new{type="agent_message",message="Example report"},24));
        File.WriteAllText(child,Meta(c,"subagent")+Raw("assistant","HiddenContent")+Message("AgentMessage","Helper message"));
        File.WriteAllText(review,Meta(g,"guardian_review")+Message("UserMessage","HiddenContent"));
        var index=new AgentSearchIndex(home,storage);
        ChatMatches Find(string query)=>AgentSearchQuery.Find(index.Threads,query,50,default);
        index.Refresh(default);
        check(index.Threads.Length==0 && !Directory.Exists(storage),"chat search off by default");
        index.Configure(true);
        index.Refresh(default);
        check(index.Status is {Threads:3,Messages:4,Skipped:0} && Find("HiddenContent").Total==0,"visible conversation messages only");
        check(Find("example").Hits[0].Id==b && Find("is:archived").Hits.Single().Id==b,"archive and ranking");
        check(Find("agent:\"Studio 1\" project:Hills \"delivery process\"").Total==1 &&
            Find("is:decision from:me").Total==1 && Find("is:decision from:codex").Total==0,"phrases, titles, decisions and project");
        check(Find("who approved the Sweden VM?").Hits.Single().Id==a && Find("delviery").Hits.Single().Approximate &&
            Find("\"delviery\"").Total==0 && Find("CAFÉ").Total==1,"typo, literal and Unicode search");
        var studio=index.Threads.Single(t=>t.Id==a);
        check(AgentSearchQuery.Find([studio,studio with {Title="Studio 10"}],"agent:\"Studio 1\"",10,default).Total==1,
            "numbered agent filters do not bleed into other agents");
        check(Find("is:subagent").Hits.Single().Id==c && Find("after:2026-11-23 before:2026-11-26").Hits.Single().Id==b &&
            Find("on:never").Error!=null,"subagents and date filters");
        check(Directory.GetFiles(cache,"*.idx").Length==3 && Directory.GetFiles(cache,"*.idx").All(path=>
            !Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains("Sweden")),"no cached message bodies");
        index.Refresh(default);
        check(index.Status.BytesRead==0,"unchanged sessions are not rescanned");
        var appended=Message("AgentMessage","Freshly appended material");
        File.AppendAllText(first,appended[..^6]);
        index.Refresh(default);
        check(Find("freshly").Total==0,"defer incomplete line");
        File.AppendAllText(first,appended[^6..]);
        index.Refresh(default);
        check(Find("freshly").Total==1 && index.Status.BytesRead==Encoding.UTF8.GetByteCount(appended),"incremental record once completed");
        index.ClearMemory();
        index.Refresh(default);
        check(Find("freshly").Total==1 && index.Status.BytesRead==0,"resume from offsets after eviction");
        File.WriteAllText(Path.Combine(cache,a+".idx"),"broken cache");
        index.ClearMemory();
        index.Refresh(default);
        check(index.Status.BytesRead>0 && Find("freshly").Total==1,"invalid index safely rebuilt");
        File.WriteAllText(first,Meta(a)+Message("UserMessage","A replacement transcript")+
            LineWithImage()+Message("AgentMessage","NEWEND"));
        string LineWithImage()=>Event(new {type="item_completed",item=new {type="UserMessage",id="only-picture",
            content=new object[]{new{type="text",text="Caption survives"},new{type="image",image_url="data:image/png;base64,"+new string('A',160000)}}}});
        index.Refresh(default);
        check(Find("freshly").Total==0 && Find("survives").Total==1 && Find("NEWEND").Total==1,
            "a larger rewrite replaces old text and preserves text alongside pictures");
        File.WriteAllText(first,Meta(a)+Message("UserMessage","A different transcript"));
        File.AppendAllText(titles,Json(new{id=a,thread_name="Changed studio"}));
        File.Delete(archived);
        index.Refresh(default);
        check(Find("freshly").Total==0 && Find("agent:Changed").Total==1 &&
            !File.Exists(Path.Combine(cache,b+".idx")),"renames, truncated and removed chats");
        File.WriteAllText(first,Meta(g)+Message("AgentMessage","Wrong identity"));
        index.Refresh(default);
        check(Find("identity").Total==0 && index.Status.Skipped==1,"recheck session identity");
        using(var cancel=new CancellationTokenSource())
        {
            cancel.Cancel();
            bool stopped=false;
            try { index.Refresh(cancel.Token); } catch(OperationCanceledException){stopped=true;}
            check(stopped,"scan cancellation");
        }
        index.Configure(false);
        check(!index.Enabled && index.Threads.Length==0 && !Directory.EnumerateFileSystemEntries(cache).Any() &&
            File.Exists(child),"clear removes only private search metadata");
        var temporary=new AgentSearchIndex(home,null);
        temporary.Configure(true);
        temporary.Refresh(default);
        check(temporary.Threads.Length==1 && !Directory.EnumerateFileSystemEntries(cache).Any(),"shell preview index is ephemeral");
        foreach(var file in new[]{first,review,child,titles}) File.Delete(file);
        foreach(var folder in new[]{sessions,archive,home,cache,storage,dir}) Directory.Delete(folder);
    }
}
