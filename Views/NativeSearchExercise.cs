using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace Daybreak;

internal partial class Launcher
{
    // The unshown Files tab takes an explicit fixture scope. The Loaded
    // handler that discovers installed apps and real preferences never runs.
    internal static async Task<string> ExerciseNameSearch()
    {
        if (!ShellTrial.Hosted || !TrialDesktop.ConsoleAvailable()) throw new InvalidOperationException();
        var sample=Directory.CreateTempSubdirectory("DaybreakNames-");
        string file=Path.Combine(sample.FullName,"Budget report.txt");
        try
        {
            File.WriteAllText(file,"A fictional task");
            using var cache=new FileSearchCache();
            var view=new Launcher(new Profile(),new([],default,null),_=>{}, "",()=>false)
            {
                _scope="Files", _fileFolders=new SearchFolders{Roots=[sample.FullName]}, FileCache=cache
            };
            try
            {
                view.Query.Text="obsolete";
                view.Query.Text="budegt";
                for(int i=0;i<100 && view._findingFiles;i++) await Task.Delay(45);
                if (view._filePage is not { Count:1,Matches.Total:1,QueryMilliseconds:>=0 } page ||
                    view.Results.SelectedItem is not Row {Entry.File: { } result} ||
                    result.File.FullPath!=file || result.Reason!="Similar spelling" ||
                    !view.FileStatus.Text.Contains(page.Engine) || page.Engine!=cache.Stats.Engine ||
                    (NativeFileSearch.Required && (page.Engine!="Rust" || cache.Stats.PackedBytes <= 0)))
                    throw new InvalidOperationException("Start filename search did not use the expected engine.");
                view.FileCache=null;
                await ChatExercise.Check(sample.FullName,view.ChatSearch,session=>view.ConnectChats(session),
                    (scope,term)=>{ view.Choose(scope); view.Query.Text=term; });
                return page.Engine;
            }
            finally { view.Close(); }
        }
        finally { File.Delete(file);sample.Delete(); }
    }
}

internal sealed partial class ShellHome
{
    internal async Task<string> ExerciseNameSearchAsync()
    {
        if (!ShellTrial.Hosted || !_trial || _closing || Tool("search")!=null || _searchScope.Roots.Length!=0)
            throw new InvalidOperationException("Expected an empty shell search scope.");
        var sample=Directory.CreateTempSubdirectory("DaybreakNames-");
        string file=Path.Combine(sample.FullName,"Budget report.txt");
        string next=Path.Combine(sample.FullName,"Annual progress report.txt");
        try
        {
            File.WriteAllText(file,"A fictional task");
            OpenTool("search");
            if (Tool("search") is not ShellSearch view) throw new InvalidOperationException("Search unavailable.");
            view.ApplyFolders(new SearchFolders{Roots=[sample.FullName]});
            view.Find("budegt");
            for(int i=0;i<100 && view.Results.Items.Count!=1;i++) await Task.Delay(45);
            var stats=view.Stats;
            if (view.Results.SelectedItem is not FileHit found || found.File.FullPath!=file ||
                found.Reason!="Similar spelling" || stats.QueryMilliseconds<0 || !view.Status.Text.Contains(stats.Engine) ||
                (NativeFileSearch.Required && (stats.Engine!="Rust" || stats.PackedBytes <= 0)))
                throw new InvalidOperationException("Shell filename search did not use the expected engine.");
            File.Move(file,next);
            for(int i=0;i<130 && view.Results.Items.Count!=0;i++) await Task.Delay(60);
            if (view.Results.Items.Count!=0 || !view.Stats.Incremental)
                throw new InvalidOperationException("Search retained a renamed result.");
            view.Find("apr");
            for(int i=0;i<100 && view.Results.Items.Count!=1;i++) await Task.Delay(45);
            if (view.Results.SelectedItem is not FileHit changed || changed.File.FullPath!=next ||
                view.Stats.Engine!=stats.Engine || (NativeFileSearch.Required && view.Stats.PackedBytes <= 0))
                throw new InvalidOperationException("Search failed to find the renamed file.");
            try
            {
                await ChatExercise.Check(sample.FullName,ShellChats,session=>ShellChats.Connect(session,ShellQuery,
                    ()=>SelectChats(false),null),(scope,term)=>{ _category=scope; ShellQuery.Text=term; FilterShellStart(); });
            }
            finally
            {
                _category="All";
                ShellQuery.Clear();
                ShellChats.Connect(_chatSession,ShellQuery,()=>SelectChats(false),null);
                FilterShellStart();
            }
            return stats.Engine;
        }
        finally
        {
            Tool("search")?.Close();
            _searchScope=new SearchFolders();
            File.Delete(file);
            File.Delete(next);
            sample.Delete();
        }
    }
}

// Run in each packaged desktop without opening a real user profile or
// launching a conversation. The fixture is archived and absent from Pulse.
internal static class ChatExercise
{
    internal static async Task Check(string folder,AgentSearchPanel panel,Action<AgentSearchSession> bind,
        Action<string,string> find)
    {
        string dir=Directory.CreateDirectory(Path.Combine(folder,"archived_sessions")).FullName;
        string id=Guid.NewGuid().ToString();
        string file=Path.Combine(dir,"rollout-sample-"+id+".jsonl");
        var session=new AgentSearchSession(new(folder,null));
        try
        {
            File.WriteAllLines(file,[
                JsonSerializer.Serialize(new{type="session_meta",payload=new{id}}),
                JsonSerializer.Serialize(new{type="event_msg",payload=new{type="user_message",message="Approved the studio layout"}})
            ]);
            bind(session);
            await session.Configure(true);
            foreach(string scope in new[]{"All","Chats"})
            {
                find(scope,scope=="Chats" ? "is:decision stduio" : "studio");
                for(int i=0;i<100 && panel.Hits.Items.Count==0;i++) await Task.Delay(50);
                if (panel.Hits.Items.Count!=1 || panel.Hits.Items[0] is not ChatHit hit ||
                    hit.Id!=id || !hit.Archived || hit.Approximate!=(scope=="Chats"))
                    throw new InvalidOperationException("Missing Codex message in Start "+scope);
            }
            panel.Show("Chats",true);
            if(panel.Hits.Items.Count!=0) throw new InvalidOperationException("Private search exposed a message.");
        }
        finally
        {
            panel.Stop();
            await session.Configure(false);
            File.Delete(file);
            Directory.Delete(dir);
        }
    }
}
