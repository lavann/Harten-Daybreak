using System;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

// Fictional hook envelopes. These tests invoke neither provider nor a command.
internal static class HookProtocolChecks
{
    private const string Session="00000000-0000-4000-8000-000000000abc";
    private const string Cwd=@"C:\Studio project";
    private const string Codex="""
        {
          "session_id":"00000000-0000-4000-8000-000000000abc",
          "transcript_path":null,"cwd":"C:\\Studio project","permission_mode":"default",
          "hook_event_name":"PermissionRequest","tool_name":"Bash","model":"test-model","turn_id":"turn-1",
          "tool_input":{"command":"dotnet test","description":"Check the layout","sandbox_permissions":"require_escalated"}
        }
        """;
    private const string Claude="""
        {
          "session_id":"00000000-0000-4000-8000-000000000abc",
          "transcript_path":"C:\\Studio\\sample.jsonl","cwd":"C:\\Studio project","permission_mode":"default",
          "hook_event_name":"PermissionRequest","tool_name":"PowerShell",
          "tool_input":{"command":"Get-Item \"annual report.txt\"","description":"Inspect a document","timeout":120000,"run_in_background":false},
          "permission_suggestions":[{"type":"setMode","mode":"acceptEdits","destination":"localSettings"}]
        }
        """;

    internal static void Run(Action<bool,string> expect)
    {
        string Envelope(string tool,object input,string cwd=Cwd,string id=Session) => JsonSerializer.Serialize(new
        {
            session_id=id,cwd,hook_event_name="PermissionRequest",tool_name=tool,tool_input=input
        });
        foreach (var (provider,json,tool) in new[]{("codex",Codex,"Bash"),("claude",Claude,"PowerShell")})
        {
            var prompt=HookProtocol.Parse(provider,json);
            expect(prompt is { Session:Session,Directory:Cwd } && prompt.Provider==provider && prompt.Tool==tool,
                "bind permission request to its validated provider, agent, directory and exact tool");
            using var original=JsonDocument.Parse(json);
            using var display=JsonDocument.Parse(prompt!.Input);
            expect(JsonElement.DeepEquals(original.RootElement.GetProperty("tool_input"),display.RootElement) &&
                !prompt.Input.Contains("permission_suggestions") && !prompt.ToString().Contains(Cwd),
                "display the complete tool input and keep it out of implicit log messages");
            foreach (var decision in new[]{"allow","deny"})
            {
                using var response=JsonDocument.Parse(HookProtocol.Response(provider,decision));
                var root=response.RootElement;
                var body=root.GetProperty("hookSpecificOutput");
                var output=body.GetProperty("decision");
                expect(root.EnumerateObject().Count()==1 && body.EnumerateObject().Count()==2 &&
                    body.GetProperty("hookEventName").GetString()=="PermissionRequest" &&
                    output.EnumerateObject().Single().Name=="behavior" && output.GetProperty("behavior").GetString()==decision,
                    "return a one-time decision with no input rewrites, approval rules, or interruptions");
            }
            foreach (string other in new[]{"","Allow","allowAlways","allow ","deny\n","ask","cancel","defer","block","approve"})
                expect(HookProtocol.Response(provider,other)=="","unrecognised choice returns no decision");
            foreach (string bad in new[]{"", "[]","null","{}", "{",json+"{}",json[..^1],new string('x',HookProtocol.MaxBytes+1),
                json.Replace("PermissionRequest","PreToolUse"),json.Replace("PermissionRequest","permissionrequest"),
                json.Replace("PermissionRequest","PermissionRequest "),json.Replace("session_id","session"),
                json.Replace("cwd","workdir"),json.Replace("tool_name","tool"),json.Replace("tool_input","args"),
                json.Replace("command","cmd"),json.Replace("\"default\"","\"dontAsk\""),
                json.Replace("\"default\"","\"bypassPermissions\""),json.Replace("\"default\"","\"plan\""),
                json.Replace("\"tool_input\":","\"agent_id\":\"child\",\"tool_input\":"),
                json.Replace("\"tool_input\":","\"additional_permissions\":{},\"tool_input\":"),
                json.Replace("\"session_id\":","\"session_id\":\"other\",\"session_id\":"),
                json.Replace("\"command\":","\"comm\\u0061nd\":\"hidden\",\"command\":"),
                json.Replace("\"command\":","\"Command\":\"hidden\",\"command\":"),
                json.Replace("\"command\":","\"updatedPermissions\":[],\"command\":"),
                json.Replace("\"command\":","\"unreviewed\":true,\"command\":"),
                json.Replace("\"command\":","\"secret\":\"value\",\"command\":"),
                json.Replace("\"description\":","\"description\":false,\"description\":"),
                json.Replace("\"command\":","\"description\":\"\\u202e\",\"command\":")})
                expect(HookProtocol.Parse(provider,bad)==null,"reject incomplete, ambiguous or unsupported hook input");
            foreach (string command in new[]{"","  ","a\tb","a\rb","a\nb","\0","one\u202etwo","set\u200bup",
                "one\u00a0two","one\u2028two","--password=sample","key --api-key=sample","x Authorization: Bearer example",
                "echo $env:ACCESS_TOKEN","type .env.local","type C:\\.ssh\\settings","https://guest:sample@example.invalid",
                "cmd --cookie sample","cmd auth=sample","cmd session-key=example",
                "https://example.invalid/?sig=demo","type sample.pem","x secret-value","-EncodedCommand example",
                new string('q',40),string.Concat(Enumerable.Repeat("long words ",420))})
                expect(HookProtocol.Parse(provider,Envelope("Bash",new{command}))==null,
                    "leave invisible, sensitive or long actions with the original provider");
            foreach (string invalid in new[]{"", "not-a-session", Guid.Empty.ToString("D")," "+Session,
                Session.Replace("-",""),"claude:"+Session,"{"+Session+"}"})
                expect(HookProtocol.Parse(provider,Envelope("Bash",new{command="whoami"},id:invalid))==null,
                    "reject noncanonical, missing and ambiguous sessions");
            foreach (string cwd in new[]{"","relative","C:room",@"\\server\share",@"C:\Studio\..\Other",
                @"C:\Studio\con",@"C:\Studio\path:stream","C:\\Studio\u200b","C:\\Studio\nOther"})
                expect(HookProtocol.Parse(provider,Envelope("Bash",new{command="dotnet test"},cwd))==null,
                    "require an unambiguous Windows directory");
            var escaped=HookProtocol.Parse(provider,Envelope("Bash",new{command="echo \"A\" && echo B"}));
            expect(escaped!=null && escaped.Input.Contains("&&") && !escaped.Input.Contains("\\u0026"),
                "show shell metacharacters visibly, never as Unicode escapes");
        }
        var read=new {file_path=@"D:\Design\café.txt",offset=1,limit=20};
        expect(HookProtocol.Parse("claude",Envelope("Read",read)) is {Tool:"Read"},"Claude local Unicode read path and bounds");
        foreach (var input in new object[]{new{file_path=".env"},new{file_path=@"C:\Studio\.env"},new {file_path="relative"},
            new{file_path=read.file_path,limit=-1},new{file_path=read.file_path,offset="12"},new{file_path=read.file_path,command="extra"}})
            expect(HookProtocol.Parse("claude",Envelope("Read",input))==null,"Claude reads require exact local path and valid parameters");
        expect(HookProtocol.Parse("claude",Codex)==null && HookProtocol.Parse("codex",Claude)==null &&
            HookProtocol.Parse("codex",Envelope("Read",read))==null,"never apply one provider's controls to another");
        expect(HookProtocol.Parse("codex",Codex.Replace("require_escalated","unknown"))==null &&
            HookProtocol.Parse("codex",Codex.Replace("Check the layout","Authorization: example"))==null,
            "unknown scope and sensitive descriptions defer");
        foreach (var bad in new[]{"Bash ","bash","MCP","AskUserQuestion","ExitPlanMode","apply_patch","Write","Edit","WebFetch","write_stdin"})
            expect(HookProtocol.Parse("claude",Envelope(bad,new{command="dotnet test"}))==null &&
                HookProtocol.Parse("codex",Envelope(bad,new{command="dotnet test"}))==null,"unsupported action defers");
        expect(HookProtocol.Parse("other",Claude)==null && HookProtocol.Response("other","allow")=="",
            "never route a decision to an unknown provider");
        expect(HookProtocol.Parse("claude",Claude.Replace("\"setMode\"","null"))==null &&
            HookProtocol.Parse("claude",Claude.Replace("\"permission_suggestions\"","\"agent_id\""))==null &&
            HookProtocol.Parse("claude",Claude.Replace("\"default\"","\"acceptEdits\""))!=null,
            "known Claude metadata is accepted without adopting permissions or a child identity");
        expect(HookProtocol.SourceLabel("Studio · Print")=="Studio · Print" &&
            HookProtocol.SourceLabel("Studio\u202efoo")=="Selected session" &&
            HookProtocol.SourceLabel("token=secret")=="Selected session", "review source labels resist spoofing");
    }
}
