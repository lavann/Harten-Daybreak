using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal static class QuestionTrackerChecks
{
    private const string A = "eeeeeeee-0000-4000-8000-000000000011";
    private const string B = "eeeeeeee-0000-4000-8000-000000000012";
    private static readonly DateTimeOffset Now = new(2030,10,14,8,21,0,TimeSpan.Zero);
    private static string Line(object payload, string type = "response_item") =>
        JsonSerializer.Serialize(new {timestamp=Now,type,payload})+"\n";
    private static string Ask(string call, params string[] titles) =>
        Line(new { type="function_call", name="request_user_input_async", status="completed", call_id=call,
            arguments=JsonSerializer.Serialize(new {questions=titles.Select(title=>new {title,options=new[]{"Private option"}})}) });
    private static string Output(string call, string output) => Line(new {type="function_call_output",call_id=call,output});
    private static string Answer(string call, int index) => Line(new
    {
        type="message",role="user",content=new[]{ new {type="input_text",
        text="<send_user_message_question_reply>\n"+JsonSerializer.Serialize(new[]{new{
            questionItemId=JsonSerializer.Serialize(new object[]{"request_user_input_async",call,index}),
            question="Original title",answer="Private answer"}})+"\n</send_user_message_question_reply>" }}
    });

    internal static void Run(string folder, Action<bool,string> expect)
    {
        var root=Path.Combine(folder,"question-fixtures");
        var home=Path.Combine(root,"home");
        var sessions=Path.Combine(home,"sessions");
        Directory.CreateDirectory(sessions);
        string file=Path.Combine(sessions,$"rollout-test-{A}.jsonl");
        string second=Path.Combine(sessions,$"rollout-test-{B}.jsonl");
        string saved=Path.Combine(root,QuestionTracker.FileName);
        var profile=new Profile{PulseThreads=[A,B]};
        var inbox=new AttentionInbox(root);
        AgentProviders reader=new(home,root);
        PulseSnapshot Read(bool privacy=false)=>reader.Read(profile.PulseThreads,privacy,Now);
        AttentionSnapshot List()=>inbox.Build(Read(),profile);
        void Append(string text)=>File.AppendAllText(file,text);
        const string call="call_opaque_1";
        const string next="call_opaque_2";
        string activity=Line(new {type="agent_message",message="Continuing with unrelated tests."},"event_msg");
        string delivered=Output(call,"{\"accepted\":true}");
        try
        {
            File.WriteAllText(file,Ask(call,"Which environment?","Which build?")+delivered);
            File.WriteAllText(second,activity);
            var first=List();
            reader=new(home,root);
            expect(List() is {Decisions:2,Error:null}, "restoring the question preview does not start a false catch-up");
            expect(first is {Decisions:2,Errors:0,Reviews:0} && first.Items.All(i=>i.QuestionKey!=null),
                "two questions, no duplicate from delivery");
            expect(first.Items[0].Agent.Summary=="Which environment?" &&
                first.Items[1].Agent.Summary=="Which build?", "questions show their own text");
            Append(activity+Line(new {type="function_call",name="unrelated"})+Line(new {type="user_message",message="Keep going"},"event_msg"));
            expect(Read().Agents.Single(a=>a.Id==A).Status=="Active" && List().Decisions==2,
                "agent can work while both questions stay outstanding");
            Append(Ask(next,"Third question?")+activity);
            expect(List().Decisions==3,"concurrent requests on one thread");
            File.AppendAllText(second,Answer(call,1));
            Append(Answer("call_unrelated",1)+Answer(call,23));
            expect(List().Decisions==3,"other thread, request and index cannot settle these questions");
            Append(Answer(call,1).TrimEnd());
            expect(List().Decisions==3,"partial answer isn't committed");
            Append("\n");
            expect(List().Decisions==2 && !List().Items.Any(i=>i.Agent.Summary=="Which build?"),
                "exact index removes just one question");
            Append(Answer(call,1)+Line(new {type="task_failed"},"event_msg"));
            expect(List() is {Decisions:2,Errors:1},"replayed answer cannot clear sibling or hide new error");
            Append(Line(new {type="task_complete",last_agent_message="Finished the checks."},"event_msg"));
            var done=List();
            expect(done is {Decisions:2,Reviews:1},"completion lives alongside unanswered questions");
            expect(!inbox.Mark(done,done.Items[0],false) && inbox.Mark(done,done.Items.Last(),false) &&
                List() is {Decisions:2,Reviews:0},"marking the report cannot clear the decision");
            var aged=reader.Read(profile.PulseThreads,false,Now.AddDays(9));
            expect(inbox.Build(aged,profile).Decisions==2,"questions have no timeout");

            var data=File.ReadAllText(saved);
            expect(!new[]{call,next,"Which","Third","Private","answer","Continuing",home}.Any(data.Contains),
                "no raw questions, answers, options, paths or tool call IDs in checkpoint");
            var hidden=Read(true);
            expect(hidden.Agents.All(a=>a.Questions.All(q=>q.Text=="")) &&
                inbox.Build(hidden,profile with {PulsePrivate=true}).Items.All(i=>i.Agent.Summary==""&&i.Agent.Name==""),
                "private mode clears all question text");
            expect(List().Items.Any(i=>i.Agent.Summary=="Which environment?"),"leaving privacy reloads original questions");
            string fill=new string('x',1024*1024+100)+"\n";
            Append(fill+activity);
            reader=new(home,root);
            expect(List().Decisions==2 && List().Items.Any(i=>i.Agent.Summary=="Third question?"),
                "restart rehydrates questions beyond latest activity window");
            Append(Answer(next,0)+fill+activity);
            reader=new(home,root);
            expect(List().Items is [{Agent.Summary:"Which environment?"}],"read an offline reply buried under more than 1 MiB");
            Append(Answer(call,0)+activity);
            expect(List().Decisions==0,"last reply clears question");
            reader=new(home,root);
            expect(List().Decisions==0,"closed requests stay closed on restart");
            Append(Ask("call_quick","Fast follow?")+delivered+fill+activity);
            expect(List().Items is [{Agent.Summary:"Fast follow?"}],"new question survives large burst between polls");
            Append(Output("call_quick","{\"accepted\":false}"));
            expect(List().Decisions==0,"delivery failure removes only matching call");
            Append(Ask("call_catchup","Continue?")+activity);
            expect(List().Decisions==1,"prepare a catch-up reply");
            Append(new string('x',4*1024*1024+99)+"\n"+Answer("call_catchup",0)+activity);
            expect(List() is {Decisions:1, Error:not null} && List().Decisions==0,
                "finish the final short block on an unchanged file during catch-up");
            var sync=Line(new {type="function_call",name="request_user_input",call_id="call_sync",
                arguments=JsonSerializer.Serialize(new {questions=new[]{new{id="one",question="First?"},new{id="two",question="Second?"}}})});
            Append(sync+activity+Output("call_sync","{\"answers\":{\"two\":{\"answers\":[\"Yes\"]}}}"));
            expect(List().Items is [{Agent.Summary:"First?"}],"synchronous answers use exact field IDs");
            File.Delete(file);
            expect(List().Decisions==1 && List().Unavailable>=1,"missing source does not answer questions");
            File.WriteAllText(file,activity);
            expect(List().Decisions==1,"truncation is not an answer");
            Append(Output("call_sync","{\"answers\":{\"one\":{\"answers\":[\"Yes\"]}}}"));
            expect(List().Decisions==0,"resolve after truncation");
            var longer = string.Concat(Enumerable.Repeat("A fictional project update. ", 12)) + "Which folder should we use?";
            Append(Ask("call_long",longer)+activity);
            expect(List().Items.Single().Agent.Summary==longer,"long questions keep their final clause");
            Append(fill+activity);
            reader=new(home,root);
            expect(List().Items.Single().Agent.Summary==longer && !File.ReadAllText(saved).Contains("fictional"),
                "recover the complete question from its checkpoint without saving its text");
            expect(Read(true).Agents.Single(a=>a.Id==A).Questions.Single().Text=="" &&
                List().Items.Single().Agent.Summary==longer,"private display clears the longer text and leaving reloads it");
            Append(Answer("call_long",0));
            expect(List().Decisions==0,"an exact reply clears the long question");
            File.WriteAllText(saved,"invalid");
            reader=new(home,root);
            Append(Ask("call_recovery","Recovered?")+activity);
            expect(List() is { Decisions:1, Error:not null } && File.ReadAllText(saved)=="invalid",
                "preserve corrupted checkpoint and report incomplete tracking");
        }
        finally
        {
            foreach (string item in new[]{file,second,saved,Path.Combine(root,AttentionInbox.FileName)}) File.Delete(item);
            Directory.Delete(sessions);
            Directory.Delete(home);
            Directory.Delete(root);
        }
    }
}
