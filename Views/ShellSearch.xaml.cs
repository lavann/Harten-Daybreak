using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Daybreak;

internal sealed partial class ShellHome
{
    private ShellSearch? _shellSearch;
    private SearchFolders _searchScope = new();

    private ShellSearch CreateShellSearch()
    {
        var window=new ShellSearch(_searchScope, scope=>_searchScope=scope, OpenDesktopItem,
            ()=>ShellAgentProfile.PulsePrivate);
        _shellSearch=window;
        window.Closed+=(_,_)=>_shellSearch=null;
        return window;
    }
}

// The shell starts without any selected folders. Authorisation for filenames
// and file contents is separate and lasts only for the current session.
internal sealed partial class ShellSearch : Window
{
    private SearchFolders _scope;
    private readonly Action<SearchFolders> _remember;
    private readonly Action<string,string?> _reveal;
    private readonly Func<bool> _private;
    private readonly FileSearchCache _cache=new();
    private CancellationTokenSource? _job;
    private bool _closed, _checking;
    internal SearchIndexStats Stats=>_cache.Stats;

    internal ShellSearch(SearchFolders scope, Action<SearchFolders> remember,Action<string,string?> reveal,Func<bool> privacy)
    {
        (_scope,_remember,_reveal,_private)=(scope,remember,reveal,privacy);
        InitializeComponent();
        var area=SystemParameters.WorkArea;
        Width=Math.Min(Width,area.Width);
        Height=Math.Min(Height,area.Height);
        Loaded+=(_,_)=>{ApplyFolders(_scope); Query.Focus();};
        Closed+=(_,_)=>{_closed=true; _job?.Cancel(); _cache.Dispose();};
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)_job?.Cancel();else if(IsLoaded)Search();};
        StateChanged+=(_,_)=>{if(WindowState==WindowState.Minimized)_job?.Cancel();};
    }

    internal void Find(string text)
    {
        if (_closed || _private()) return;
        if (!string.IsNullOrWhiteSpace(text)) Query.Text=text;
        Query.Focus();
        Query.SelectAll();
    }

    internal void ApplyFolders(SearchFolders folders)
    {
        _job?.Cancel();
        _cache.Clear();
        _scope=folders;
        _remember(folders);
        ChooseRoots.IsEnabled=Query.IsEnabled=RefreshButton.IsEnabled=!_private();
        TextOnly.IsEnabled=Both.IsEnabled=folders.ContentRoots.Length!=0 && !_private();
        if (!Both.IsEnabled) Names.IsChecked=true;
        Location.Text=_private()?"Private display":folders.Roots.Length==0?"No folders selected":
            $"{folders.Roots.Length} folder(s)   ·   {folders.ContentRoots.Length} with content search   ·   This session";
        Search();
    }

    private void FoldersClick(object sender,RoutedEventArgs e)
    {
        if (_private()) return;
        var picker=new SearchFoldersEditor(this,_scope);
        picker.BrowseButton.Visibility=Visibility.Collapsed;
        picker.SaveButton.Content="Use for session";
        if(picker.ShowDialog()==true && picker.Result is { } selected && !_closed && !_private()) ApplyFolders(selected);
    }

    private void ChangeMode(object sender,RoutedEventArgs e)=>Search();
    private void Typed(object sender,TextChangedEventArgs e){ if(IsLoaded)Search(); }
    private void Rebuild(object sender,RoutedEventArgs e)=>Search(true);

    private async void Search(bool force=false)
    {
        _job?.Cancel();
        Results.ItemsSource=null;
        ShowFile.IsEnabled=false;
        string text=Query.Text.Trim();
        Hint.Visibility=Query.Text.Length==0?Visibility.Visible:Visibility.Hidden;
        if (_closed || _private()) {Status.Text="Leave Private display to search.";return;}
        if (_scope.Roots.Length==0) {Status.Text="Choose folders to search names. You can enable contents for individual folders.";return;}
        bool contents=TextOnly.IsChecked==true||Both.IsChecked==true;
        if (TextOnly.IsChecked==true&&!ContentSearch.CanSearch(text)) {Status.Text="Enter a word or phrase to search inside files.";return;}
        using var request=_job=new CancellationTokenSource();
        var token=request.Token;
        var scope=_scope;
        try
        {
            Status.Text="Checking selected folders…";
            await Task.Delay(force?1:130,token);
            var page=await _cache.FindAsync(scope,text,100,force,token,TextOnly.IsChecked!=true);
            token.ThrowIfCancellationRequested();
            var matches=page.Matches;
            bool partial=page.Truncated || page.Skipped>0;
            string? error=matches.Error;
            if (contents && error==null && ContentSearch.CanSearch(text))
            {
                Status.Text="Reading supported files in the folders you selected…";
                await Task.Delay(force?1:310,token);
                var found=await _cache.FindContentsAsync(page,scope,text,100,token);
                token.ThrowIfCancellationRequested();
                matches=FileResults.Combine(matches,found);
                error=found.Error;
                partial|=found.Truncated;
            }
            if (_private())return;
            Results.ItemsSource=matches.Hits;
            Results.SelectedItem=matches.Hits.FirstOrDefault();
            Status.Text=error??$"{matches.Hits.Count:N0} shown   ·   {page.Count:N0} indexed   ·   F5 to refresh"+
                (partial?"   ·   Partial results":"");
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) when(FilesWindow.Expected(ex))
        {if(!token.IsCancellationRequested)Status.Text="Couldn’t search this location. Check the selected folders.";}
        finally{if(_job==request)_job=null;}
    }

    private void Selected(object sender,SelectionChangedEventArgs e)=>ShowFile.IsEnabled=!_checking && Results.SelectedItem is FileHit;
    private void Done(object sender,RoutedEventArgs args)=>Close();
    private void Choose(object sender,MouseButtonEventArgs e)
    { if(e.ChangedButton==MouseButton.Left && sender is ListBoxItem {IsSelected:true}) Reveal(); }
    private void SelectFile(object sender,RoutedEventArgs e)=>Reveal();

    private async void Reveal()
    {
        if (_closed||_private()||_checking||Results.SelectedItem is not FileHit hit)return;
        _checking=true;
        ShowFile.IsEnabled=false;
        var scope=_scope;
        bool valid=false;
        try { valid=await Task.Run(()=>FileInventory.IsCurrent(hit.File,scope.Roots)).WaitAsync(TimeSpan.FromSeconds(8)); }
        catch(Exception ex) when(FilesWindow.Expected(ex)) { }
        finally { _checking=false; }
        if (_closed||_private()||!ReferenceEquals(scope,_scope)||!ReferenceEquals(Results.SelectedItem,hit))return;
        if (!valid) {Status.Text="File changed or disappeared. Refresh to verify.";return;}
        _reveal(Path.GetDirectoryName(hit.File.FullPath)!,hit.File.FullPath);
        ShowFile.IsEnabled=true;
    }

    private void Keys(object sender,KeyEventArgs e)
    {
        if (e.Key==Key.Escape) Close();
        else if (e.Key==Key.F5 && !e.IsRepeat) Search(true);
        else if (e.Key==Key.Enter && Keyboard.FocusedElement is not Button && !e.IsRepeat) Reveal();
        else if (e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control) { Query.Focus();Query.SelectAll(); }
        else if (e.Key==Key.Down && Query.IsKeyboardFocused && Results.Items.Count>0)
        { Results.SelectedIndex=0; Results.Focus(); }
        else return;
        e.Handled=true;
    }
}
