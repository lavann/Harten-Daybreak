using System;
using System.IO;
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
