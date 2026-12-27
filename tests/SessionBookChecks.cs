using System;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class SessionBookChecks
{
    internal static void Run(string folder,Action<bool,string> expect)
    {
        var directory=Path.Combine(folder,"session-test");
        var time=DateTimeOffset.UtcNow;
        var area=new WorkspaceBounds(0,0,1280,720);
        var bounds=new WorkspaceBounds(100,120,640,480);
        var first=Guid.NewGuid();
        var files=new FilesSession([new(new(@"C:\Studio"),new(@"D:\"),true),new(new(@"C:\Art"))],1,true);
        var app=new WorkspaceWindow(new string('A',64),"Studio",new string('B',64),new string('C',64),
            "Primary",area,bounds,"Normal","app:"+new string('D',64));
        var apps=new AppSession([app],[new(app.AppKey,app.App,app.CatalogId)]);
        var entry=new DesktopSession(Guid.NewGuid(),"Morning",time,apps,files,null)
            { Desktop=first, Frame=new("Primary",area,bounds,"Maximized") };
        var shell=new DesktopSession(Guid.NewGuid(),"Draft",time,null,null,
            new([new("files","Primary",area,bounds,"Normal")],files));
        var userpath=Path.Combine(directory,"sessions.json");
        var shellpath=Path.Combine(directory,"shell-sessions.json");
        try
        {
            var library=new SessionLibrary(directory,false);
            var trial=new SessionLibrary(directory,true);
            expect(library.Book.Mode=="Off" && !Directory.Exists(directory),"opening Sessions is read-only");
            expect(entry.Valid(false) && !entry.Valid(true) && shell.Valid(true) && !shell.Valid(false),
                "Windows and independent shell sessions are separate");
            var reduced=entry.Select([], [0],false);
            expect(reduced.Files is {Tabs.Length:1, ActiveTab:0} && reduced.Files.Tabs[0].RightActive &&
                reduced.Apps!.Count==0 && reduced.Frame!=null,"tab checklist preserves split and chooses a remaining active tab");
            expect(entry.Select([app.AppKey],[],false) is { Files:null,Frame:null,Apps.Count:1 } &&
                !entry.Select([],[],false).Valid(false),"checklist cannot restore an empty session");
            expect(!shell.Select([],[],false).Valid(true) && shell.Select([],[1],false).Valid(true),
                "shell files slot follows tab selections");
            var workspace=Guid.NewGuid().ToString("D");
            var linked=entry with {WorkspaceId=workspace,Personalise=true};
            var current=entry with {Id=Guid.NewGuid(),Name="Latest"};
            var book=library.Book.Put(linked).Remember(current);
            expect(ReferenceEquals(book.Remember(current with {Saved=time.AddSeconds(30)}),book),
                "skip identical automatic writes");
            library.Save(book with { Mode="Automatic" });
            trial.Save(trial.Book.Put(shell));
            var read=new SessionLibrary(directory,false);
            var again=new SessionLibrary(directory,true);
            expect(read.Book.SignInPlan(true,true,true,false,false)=="Automatic" &&
                read.Book.SignInPlan(true,true,true,false,true)=="Review" &&
                read.Book.SignInPlan(false,true,true,false,false)=="Off" &&
                read.Book.SignInPlan(true,false,true,false,false)=="Off" &&
                read.Book.SignInPlan(true,true,false,false,false)=="Off" &&
                read.Book.SignInPlan(true,true,true,true,false)=="Off",
                "automatic restore requires sign-in, active registration, visible session and healthy startup");
            expect(read.Error==null && read.Book.Mode=="Automatic" && read.Book.Latest!.SameLayout(entry) &&
                read.Book.Linked(workspace)?.Name=="Morning" && read.Book.Latest.Files!.Tabs[0].Right!.Folder==@"D:\",
                "persistent layout, link, launch metadata and tabs round-trip");
            expect(again.Error==null && again.Book.Mode=="Off" && again.Book.Named.Single().Shell!.Files!.ActiveTab==1,
                "shell can restore explicitly saved template without command centre preferences");
            var privateData=File.ReadAllText(userpath);
            expect(!privateData.Contains("ProcessId") && !privateData.Contains("Title") &&
                !privateData.Contains("CommandLine") && !privateData.Contains("Arguments"),"no saved process ids or commands");
            var after=read.Book.Checkpoint().Remember(entry with {Id=Guid.NewGuid(),Desktop=Guid.NewGuid(),Files=null,Frame=null});
            var interrupted=after.KeepInterrupted();
            expect(interrupted.Interrupted?.Desktop==after.Latest?.Desktop &&
                interrupted.Recovery?.Desktop==first && interrupted.Valid(false),
                "unexpected exit recovery does not overwrite sign-in recovery");
            expect(after.Recovery!.Files!=null && after.Desktops.Single().Desktop==first && after.Latest!.Files==null,
                "sign-in snapshot survives partial refreshes and virtual desktop changes");
            read.Save(after);
            expect(new SessionLibrary(directory,false).Book.Recovery?.Files?.ActiveTab==1,
                "pre-login rescue copy survives relaunch");
            bool stale=false;
            try { library.Save(library.Book with {Mode="Review"}); } catch(IOException){ stale=true; }
            expect(stale, "a stale writer cannot overwrite a newer session");
            expect(!new SessionBook {Mode="Automatic"}.Valid(true) && !(after with {Mode="script"}).Valid(false),
                "no automatic shell boot or custom actions from storage");
            expect(!(after with {Named=[entry,entry with {Id=Guid.NewGuid(),Name="MORNING"}]}).Valid(false),
                "reject duplicate session names");
            var invalid="""{"Version":1,"Mode":"Automatic","Named":[null]}""";
            File.WriteAllText(userpath,invalid);
            var broken=new SessionLibrary(directory,false);
            expect(broken.Error!=null && broken.Book.Mode=="Off" && File.ReadAllText(userpath)==invalid,
                "corrupt configuration leaves startup disarmed and bytes intact");
            expect(SessionStartup.Command(@"C:\Applications\Harten Daybreak.exe")==
                "\"C:\\Applications\\Harten Daybreak.exe\" --sign-in","exact quoted sign-in command has no user arguments");
            foreach (var bad in new[]{@"\\host\app.exe","daybreak.exe",@"C:\bad\..\tool.exe","C:\\bad\"file.exe",@"C:\a.cmd",@"C:\dotnet.exe"})
            {
                bool rejected=false;
                try { SessionStartup.Command(bad); } catch(InvalidOperationException){rejected=true;}
                expect(rejected,"reject unstable or ambiguous sign-in target");
            }
        }
        finally
        {
            File.Delete(userpath); File.Delete(shellpath);
            if (Directory.Exists(directory)) Directory.Delete(directory);
        }
    }
}
