using System;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

internal static class AppSessionChecks
{
    internal static void Run(string folder, Action<bool,string> expect)
    {
        static string Key(char c) => new(c,64);
        static WorkspaceWindow Window(string appKey, string name, char id, string? catalog = null) =>
            new(appKey,name,Key(id),Key(id),@"\\.\DISPLAY1",new(0,0,1920,1080),
                new(100,80,960,675),"Normal",catalog);

        var chat = new TaskbarPin(Key('A'),"Studio","app:" + Key('B'));
        var chrome = new TaskbarPin(Key('C'),ChromeProfiles.Browser,ChromeProfile:true);
        const string file = @"C:\Program Files\Sample\Canvas.exe";
        var canvas = new TaskbarPin(AppSession.ImageKey(file),"Canvas",Executable:file,Fingerprint:Key('F'));
        var slots = new WorkspaceWindow[]
        {
            Window(chat.Key,chat.Name,'1',chat.CatalogId),
            Window(chat.Key,chat.Name,'2',chat.CatalogId) with { State="Maximized" },
            Window(chrome.Key,chrome.Name,'3') with { State="Minimized" },
            Window(canvas.Key,canvas.Name,'4'),
            Window(Key('D'),"Layout example",'5')
        };
        var data = new AppSession(slots,[chat,chrome,canvas]);
        expect(AppSession.Empty.Valid && AppSession.Empty.Count==0 && AppSession.Empty.Items.Length==0,
            "an empty app list permits a standalone Files session");
        expect(data.Valid && data.Count==5 && data.Items.Length==4 && data.Items[0].Count==2,
            "multi-window applications are grouped once for review");
        expect(data.Items[0].AutoEligible && data.Items[1].AutoEligible &&
            !data.Items[2].AutoEligible && data.Items[2].CanReopen && data.Items[2].Detail.Contains(file) &&
            !data.Items[3].CanReopen, "ordinary executables require manual approval and display their path");
        string json = JsonSerializer.Serialize(data);
        var read = JsonSerializer.Deserialize<AppSession>(json)!;
        expect(read.Valid && read.Windows.SequenceEqual(slots) && read.Launchers.SequenceEqual(data.Launchers) &&
            !json.Contains("Title") && !json.Contains("ProcessId") && !json.Contains("Handle") &&
            !json.Contains("Arguments"), "session contains geometry and explicit launch identities only");
        expect(data.Select([chat.Key,chat.Key,"unrecognised"]) is { Valid:true, Count:2, Launchers.Length:1 } &&
            data.Select([slots[4].AppKey]) is { Valid:true,Count:1, Launchers.Length:0 } &&
            data.Select([]).Count==0, "restore subset retains whole app groups and strips unrelated launch targets");
        expect(data.MissingLaunchers([],true).SequenceEqual([chat,chrome]) &&
            data.MissingLaunchers([],false).SequenceEqual([chat,chrome,canvas]) &&
            data.MissingLaunchers([slots[0]],true).SequenceEqual([chrome]) &&
            data.MissingLaunchers(slots,false).Length==0,"reopen missing apps once and never auto-launch a stored executable");
        expect(data.Missing([slots[0],slots[2]]).Select(i => i.Key).SequenceEqual([canvas.Key,slots[4].AppKey]),
            "one remaining window prevents reopening an existing app");
        expect(!AppSession.AbnormalExit(false,true,259) && !AppSession.AbnormalExit(true,false,1) &&
            !AppSession.AbnormalExit(true,true,0) && AppSession.AbnormalExit(true,true,1),
            "only confirmed nonzero process exits are reported");
        expect(!(data with { Windows=[slots[0], slots[0]] }).Valid &&
            !(data with { Launchers=[chat,chat] }).Valid &&
            !(data with { Launchers=[chat with { Key=Key('E') }] }).Valid &&
            !(data with { Launchers=[chat with { Name="Different app" }] }).Valid &&
            !(data with { Launchers=[chat with { CatalogId="app:"+Key('E') }] }).Valid &&
            !(data with { Launchers=[chrome with { ChromeProfile=false,CatalogId=chat.CatalogId }] }).Valid,
            "duplicates, unbound identities, profile substitution and launcher changes are rejected");
        foreach (string bad in new[] { @"\\example.invalid\app.exe", @"C:\Apps\Tool.exe /x", @"C:\Bad.cmd",
            @"C:\Windows\System32\cmd.exe", @"C:\Apps\chrome.exe", @"C:\Apps\mshta.exe", @"C:\x\PowerShell.exe",
            @"C:\Apps\runner.lnk", @"C:\Apps\..\Studio.exe", @"C:\Apps\WindowsApps\Sample.exe", @"C:\Apps\Demo.exe:file.exe" })
        {
            var invalid = canvas with { Executable=bad, Key=AppSession.ImageKey(bad) };
            expect(!new AppSession([slots[3] with { AppKey=invalid.Key }],[invalid]).Valid,
                "refuse a host, script, indirect path or command line");
        }
        expect(!(data with { Launchers=[canvas with { Executable=@"C:\Apps\Replaced.exe" }] }).Valid &&
            !(data with { Windows=[slots[0] with { SessionKey="title" }],Launchers=[] }).Valid &&
            !(data with { Windows=[slots[0] with { CaptionKey="document.txt" }],Launchers=[] }).Valid &&
            !(data with { Windows=[slots[0] with { State="Hidden" }],Launchers=[] }).Valid,
            "no stored live identifiers, captions or arbitrary window states");
        expect(!new AppSession([null!],[]).Valid && !new AppSession([], [null!]).Valid &&
            !new AppSession(null!,[]).Valid && !new AppSession([],null!).Valid, "fail closed on malformed arrays");
    }
}
