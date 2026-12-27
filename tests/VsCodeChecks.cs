using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal static class VsCodeChecks
{
    internal static void Run(string folder, Action<bool,string> expect)
    {
        var now = DateTimeOffset.UtcNow;
        var provider = new VsCodeProvider(folder);
        const string all = "vscode:all";
        var registry = new AgentProviders([provider]);
        const string studio = "ws-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string design = "ws-bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        var root = Directory.CreateDirectory(Path.Join(folder, "vscode")).FullName;
        string PathFor(char token) => Path.Join(root, "window-" + new string(token, 32) + ".json");
        void Write(char file, string workspace, int tasks, int debug, string kind, int age = 0, bool closed = false)
        {
            var heartbeat = now.AddSeconds(-age);
            File.WriteAllText(PathFor(file), JsonSerializer.Serialize(new
            {
                publisher = "harten.daybreak-activity", version = 1, heartbeat, workspace, tasks, debug,
                focused = true, closed, events = new[] {
                    new { kind = "task-start", at = heartbeat.AddSeconds(-4) },
                    new { kind, at = heartbeat.AddSeconds(-1) } }
            }));
        }
        AgentEntry Read(string id = all, bool privacy = false) => registry.Read([id], privacy, now).Agents.Single();
        try
        {
            expect(registry.Choices() is [{ Id: all }] && Read() is { Status:"Unknown", CanOpen:false },
                "VS Code bridge can be selected before setup");
            Write('a',studio,0,0,"task-ok");
            expect(Read() is { Completed:true, Status:"Idle", CanOpen:false } && Read().Updated == now.AddSeconds(-1),
                "task result uses event time rather than the liveness heartbeat");
            expect(provider.Recent(now) is [{ Completed:true, Status:"Idle" }, { Status:"Active" }],
                "task starts and completions between polls both appear");
            Write('a',studio,1,0,"task-start");
            expect(provider.Recent(now,studio).First().Completed &&
                !provider.Recent(now.AddMilliseconds(1),studio).First().Completed,
                "each poll shares one immutable VS Code snapshot and the next poll sees new updates");
            Write('a',studio,0,0,"task-ok");
            Write('b',design,0,1,"debug-start",2);
            expect(Read() is { Status:"Active", Completed:false } && Read("vscode:"+studio).Completed &&
                registry.Choices().Count == 3, "all windows and individual workspaces stay distinct");
            expect(Read(all,true) is { Summary:"", Name:"" } && provider.Recent(now,studio).Count == 2,
                "private VS Code display and per-workspace history");
            Write('b',design,0,0,"debug-stop");
            expect(Read("vscode:"+design) is { Status:"Idle", Completed:false }, "debug end has no invented success");
            Write('a',studio,0,0,"task-error",2);
            expect(Read("vscode:"+studio).Status == "Error", "nonzero task exit requests attention");
            Write('a',studio,0,0,"task-stop");
            expect(Read("vscode:"+studio) is { Status:"Idle", Completed:false }, "unknown exit has no success claim");
            Write('a',studio,1,0,"task-start",92);
            expect(Read("vscode:"+studio).Status == "Stale", "stale window heartbeat stops counting live tasks");
            Write('a',studio,1,0,"task-start",closed:true);
            expect(Read("vscode:"+studio).Status == "Idle", "clean shutdown supersedes activity");
            Write('a',studio,1,0,"task-start",-360);
            expect(Read("vscode:"+studio).Status == "Unknown", "future liveness is unavailable");
            Write('a',studio,1,0,"task-start",86401);
            expect(Read("vscode:"+studio).Status == "Unknown", "expired window no longer retained");
            Write('a',studio,0,0,"untrusted content");
            expect(Read("vscode:"+studio).Status == "Unknown" && provider.Recent(now,studio).Count == 0,
                "provider rejects arbitrary descriptions");
            foreach (var bad in new[]{"null","{","[]",new string(' ',16385)})
            {
                File.WriteAllText(PathFor('a'),bad);
                expect(Read("vscode:"+studio).Status=="Unknown" && Read("vscode:"+design).Status=="Idle",
                    "invalid and oversized windows are isolated");
            }
            expect(provider.Recent(now,"../other").Count == 0 && new VsCodeProvider(@"\\server\share")
                .Read(["all"],false,now).Agents.Single().Status == "Unknown", "no remote or injected feed paths");
        }
        finally
        {
            File.Delete(PathFor('a'));
            File.Delete(PathFor('b'));
            Directory.Delete(root);
        }
    }
}
