using System;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class ShellProjectsChecks
{
    internal static void Run(string folder,Action<bool,string> expect)
    {
        var root=Path.Combine(folder,"shell-project-fixture");
        string path=Path.Combine(root,ShellProjectStore.FileName);
        var work=new ShellProjects();
        var untouched=new ShellProjectStore(root);
        var profile=WorkProfile.Defaults.Single(p=>p.Name=="Gaming");
        var sample=ShellProject.New("Art") with {ProfileId=profile.Id,LayoutId=Guid.NewGuid(),
            Journal=new("Design sample",["Check size"],[@"C:\Samples"]),Agents=["local:artist"]};
        work.Select(sample);
        expect(work.Active?.PauseWeather==true && work.Active.BackgroundApps.Length==0 &&
            work.Active.MeterSeconds==10 && !Directory.Exists(root),"shell workspace starts without storage or priority changes");
        work.UseProfile(null);
        expect(work.Active==null && work.Current?.ProfileId==sample.ProfileId,"temporary profile preserves project preference");
        work.Select(ShellProject.New("Gallery"));
        work.Remove();
        expect(work.Current?.Name=="Art" && work.Active?.PulseSeconds==30,"switching projects applies the linked profile");
        bool Invalid(ShellProject item)
        {
            try { work.Select(item); return false; }
            catch(InvalidDataException){return true;}
        }
        expect(Invalid(ShellProject.New("ART")) && Invalid(sample with {Name=" "}) && Invalid(sample with{Id=Guid.Empty}),
            "no ambiguous shell projects");
        expect(Invalid(sample with {ProfileId="unknown"}) && Invalid(sample with {LayoutId=Guid.Empty}),
            "only known profiles and real session identifiers");
        expect(Invalid(sample with { Agents=["local:bad/path"] }) &&
            Invalid(sample with {Agents=["local:two","local:two"]}),"valid unique agent references");
        expect(Invalid(sample with {Journal=new("",[],[@"\\server\test"])}) &&
            Invalid(sample with {Journal=new("",[],[@"C:\"])}) &&
            Invalid(sample with {Journal=new("",["text\ntext"],[])}),"local project folders and plain reminders");
        try
        {
            untouched.Save(sample);
            var again=new ShellProjectStore(root);
            var saved=again.Items.Single();
            expect(saved.Name==sample.Name && saved.Agents.Single()=="local:artist" && saved.LayoutId==sample.LayoutId &&
                saved.Profile?.Name=="Gaming" && saved.Journal.Folders.Single()==@"C:\Samples" &&
                saved.Journal.Note=="Design sample" && saved.Journal.Reminders.Single()=="Check size",
                "explicit project save restores linked IDs and journal");
            expect(!File.ReadAllText(path).Contains("BackgroundApps",StringComparison.Ordinal),"no launch arguments or work-profile actions");
            var stale=new ShellProjectStore(root);
            again.Forget(sample.Id);
            expect(new ShellProjectStore(root).Items.Length==0 && work.Current!=null,"removing a saved copy keeps the session");
            bool collision=false;
            try{ stale.Save(sample); }catch(IOException){collision=true;}
            expect(collision,"detect concurrent edits to the saved library");
            const string bad="""{"Version":1,"Items":[null]}""";
            File.WriteAllText(path,bad);
            bool failed=false;
            try{ _=new ShellProjectStore(root); }catch(Exception e)when(SessionLibrary.Expected(e)){failed=true;}
            expect(failed && File.ReadAllText(path)==bad,"invalid shell project collection preserved");
            var repo=Directory.CreateDirectory(Path.Combine(root,"Mock repo")).FullName;
            var admin=Directory.CreateDirectory(Path.Combine(repo,".git")).FullName;
            string head=Path.Combine(admin,"HEAD"), note=Path.Combine(repo,"Release notes.md");
            try
            {
                File.WriteAllText(head,"ref: refs/heads/studio\n");
                File.WriteAllText(note,"Local fixture");
                var data=ProjectFolders.ReadAsync([repo],default,allowGit:false).GetAwaiter().GetResult();
                expect(data.Repositories.Single() is {Branch:"studio",Changes:null,Commits.Count:0,Warning:null},
                    "shell reads HEAD without starting Git");
                expect(data.Recent.Single().RelativePath=="Release notes.md" &&
                    ProjectSource.ResolveFile(data.Recent.Single(),[repo])==note,
                    "project file reveals a validated path under a linked folder");
            }
            finally
            {
                File.Delete(head); File.Delete(note); Directory.Delete(admin); Directory.Delete(repo);
            }
        }
        finally
        {
            File.Delete(path);
            if(Directory.Exists(root)) Directory.Delete(root);
        }
    }
}
