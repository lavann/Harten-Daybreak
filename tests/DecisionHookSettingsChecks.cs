using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Daybreak;

internal static class DecisionHookSettingsChecks
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern bool CreateHardLinkW(string link,string file,nint reserved);

    internal static void Run(string folder,Action<bool,string> expect)
    {
        if (!OperatingSystem.IsWindows()) return;
        string root=Directory.CreateDirectory(Path.Join(folder,"hook "+Guid.NewGuid().ToString("N"))).FullName;
        string exe=Path.Join(root,"Harten.Daybreak.exe");
        File.WriteAllText(exe,"Synthetic file, never launched.");
        try
        {
            foreach (string provider in new[]{"codex","claude"}) Provider(root,provider,exe,expect);
            foreach (string path in new[]{"relative.exe", @"\\example.invalid\share\fake.exe",exe+":stream",
                Path.Join(root,"daybreak'&.exe"),Path.Join(root,"$tool.exe"),Path.Join(root,"a%X%.exe"),
                Path.Join(root,"daybreak\u2019.exe"),Path.Join(root,"daybreak.cmd"),Path.Join(root,"dotnet.exe")})
                expect(Refuses(()=>new DecisionHookSettings("codex",path,root).Enable()),
                    "refuse unsafe hook path without invoking it");
            expect(Refuses(()=>new DecisionHookSettings("other",exe,root).Enable()) &&
                Refuses(()=>new DecisionHookSettings("claude",exe,@"\\unavailable\share").Enable()),
                "never configure unrecognised providers or remote homes");
        }
        finally
        {
            File.Delete(exe);
            Directory.Delete(root);
        }
    }

    private static bool Refuses(Action operation)
    {
        try { operation(); return false; }
        catch (Exception ex) when (ActivityRules.Expected(ex)) { return true; }
    }

    private static void Provider(string root,string provider,string exe,Action<bool,string> expect)
    {
        bool codex=provider=="codex";
        string home=Path.Join(root,provider);
        DecisionHookSettings Setup() => new(provider,exe,home);
        var registration=Setup();
        string config=registration.PathName;
        string guard=config+".daybreak.lock";
        string linked=Path.Join(root,provider+"-linked");
        try
        {
            expect(config==Path.Join(home,codex?"hooks.json":"settings.json") &&
                !registration.Installed() && !Directory.Exists(home),"status checks are read only");
            registration.Disable();
            expect(!Directory.Exists(home),"no-op removal leaves an absent provider home alone");
            registration.Enable();
            byte[] enabled=File.ReadAllBytes(config);
            using var doc=JsonDocument.Parse(enabled);
            var events=doc.RootElement.GetProperty("hooks");
            var group=events.GetProperty("PermissionRequest").EnumerateArray().Single();
            var handler=group.GetProperty("hooks").EnumerateArray().Single();
            expect(events.EnumerateObject().Count()==1 && handler.GetProperty("timeout").GetInt32()==75 &&
                handler.GetProperty("type").GetString()=="command" &&
                group.GetProperty("matcher").GetString()==(codex?"^Bash$":"^(Bash|PowerShell|Read)$"),
                "only supported permission requests have one bounded handler");
            string? command=handler.GetProperty("command").GetString();
            expect(codex ? command==$"& '{exe}' --decision-hook codex | Out-String -Stream" :
                command==exe && handler.GetProperty("args").EnumerateArray().Select(a=>a.GetString())
                    .SequenceEqual(["--decision-hook","claude"]),"spaced executable path and separate provider arguments");
            registration.Enable();
            expect(Setup().Installed() && File.ReadAllBytes(config).SequenceEqual(enabled),
                "enable is idempotent after process restart");
            registration.Disable();
            registration.Disable();
            expect(!registration.Installed() && File.ReadAllText(config)=="{}","disable removes only the owned group");

            foreach(string original in new[]{"""{"theme": "night","count":1.000}""",
                """{"theme": "café ☀","hooks":{ "Stop" : [{"hooks":[{"type":"command","command":"example"}]}] }}""",
                "\r\n{ \"hooks\": { \"SessionStart\":[] }, \"untouched\": \"\\u00e9\" }\r\n"})
            {
                File.WriteAllText(config,original,new UTF8Encoding(true));
                var before=File.ReadAllBytes(config);
                var fresh=Setup();
                fresh.Enable();
                expect(fresh.Installed(),"existing provider settings accept the one new entry");
                Setup().Disable();
                expect(before.SequenceEqual(File.ReadAllBytes(config)),"preserve unrelated bytes, UTF-8 BOM and whitespace");
            }
            File.WriteAllText(config,"{\"hooks\":{}}");
            registration=Setup();
            registration.Enable();
            expect(Setup().Installed(),"registration can use a pre-existing empty hooks object");
            registration.Disable();
            expect(!Setup().Installed(),"empty hooks leave no executable registration on removal");

            // Reordering the keys is a normal change by a provider or formatter.
            // Only the exact matching request entry can be removed on a fresh read.
            string entry=events.GetRawText()[1..^1];
            const string other="\"Stop\":[]";
            string reordered="{\"hooks\":{"+other+", "+entry+"}}";
            File.WriteAllText(config,reordered);
            Setup().Disable();
            expect(File.ReadAllText(config)=="{\"hooks\":{"+other+"}}","remove a non-leading entry without touching its neighbours");

            byte[] badUtf8=[.."{\"theme\":\""u8,0xff,.."\"}"u8];
            File.WriteAllBytes(config,badUtf8);
            expect(Refuses(Setup().Enable) && File.ReadAllBytes(config).SequenceEqual(badUtf8),
                "reject malformed UTF-8 even in unrelated settings");

            File.WriteAllText(config,"{}");
            var pending=Setup();
            expect(!pending.Installed(),"empty provider file has no hook");
            File.WriteAllText(config,"{\"changed\":true}");
            expect(Refuses(pending.Enable) && File.ReadAllText(config)=="{\"changed\":true}",
                "external changes during confirmation abort the save");
            using (File.Open(guard,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
                expect(Refuses(Setup().Enable),"a concurrent setup operation holds an exclusive lock");
            File.Delete(guard);
            foreach (string invalid in new[]{"", "{", "[]", """{"hooks":null}""",
                """{"hooks":[],"hooks":{}}""", """{"hooks":{"permissionrequest":[]}}""",
                """{"hooks":{"PermissionRequest":[{"hooks":[{"type":"command","command":"external"}]}]}}""",
                """{"hooks":{"Stop":42}}""", """{"hooks":{"PermissionRequest":[]}}""",
                """{"disableAllHooks":true}""", new string('x',256*1024+1)})
            {
                File.WriteAllText(config,invalid);
                expect(Refuses(Setup().Enable) && File.ReadAllText(config)==invalid,
                    "refuse a conflict or malformed provider settings without overwriting it");
            }
            string edited=Encoding.UTF8.GetString(enabled).Replace("\"timeout\":75","\"timeout\":74");
            File.WriteAllText(config,edited);
            expect(Refuses(Setup().Disable) && File.ReadAllText(config)==edited,
                "a modified registration is not owned by this installation");
            File.WriteAllText(config,"{}");
            if (CreateHardLinkW(linked,config,0))
                expect(Refuses(Setup().Enable) && File.ReadAllText(linked)=="{}","refuse linked settings");
        }
        finally
        {
            File.Delete(linked);
            File.Delete(guard);
            File.Delete(config);
            if (Directory.Exists(home)) Directory.Delete(home);
        }
    }
}
