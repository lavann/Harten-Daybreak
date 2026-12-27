using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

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
    private readonly DispatcherTimer _timer=new(DispatcherPriority.Background) { Interval=SearchFeedback.RefreshInterval };
    private CancellationTokenSource? _job;
    private bool _closed, _checking, _interrupted;
    internal SearchIndexStats Stats=>_cache.Stats;

    internal ShellSearch(SearchFolders scope, Action<SearchFolders> remember,Action<string,string?> reveal,Func<bool> privacy)
    {
        (_scope,_remember,_reveal,_private)=(scope,remember,reveal,privacy);
        InitializeComponent();
        var area=SystemParameters.WorkArea;
        MinWidth=Math.Min(MinWidth,area.Width);
        MinHeight=Math.Min(MinHeight,area.Height);
        Width=Math.Min(Width,area.Width);
        Height=Math.Min(Height,area.Height);
        _timer.Tick+=(_,_)=>CheckFiles();
        Loaded+=(_,_)=>{ApplyFolders(_scope); Query.Focus();};
        Closed+=(_,_)=>{_closed=true; _timer.Stop(); _job?.Cancel(); _cache.Dispose();};
        IsVisibleChanged+=(_,_)=>SyncVisibility();
        StateChanged+=(_,_)=>SyncVisibility();
    }

    private void SyncVisibility()
    {
        if (_closed || !IsVisible || WindowState==WindowState.Minimized)
        {
            _timer.Stop();
            _interrupted|=_job!=null;
            _job?.Cancel();
        }
        else if (IsLoaded && !_private() && _scope.Roots.Length>0)
        {
            if (_interrupted) Search(background:true);
            else _timer.Start();
        }
    }

    private void CheckFiles()
    {
        if (_closed || _checking || _job!=null || Results.IsMouseCaptureWithin || _private() ||
            !IsVisible || WindowState==WindowState.Minimized || !_cache.NeedsRefresh) return;
        Search(background:true);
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
            (folders.Roots.Length==1?"1 folder":$"{folders.Roots.Length} folders")+
            $"  ·  {folders.ContentRoots.Length} with contents  ·  This session";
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

    private void Present(FileMatches matches,bool retain)
    {
        var previous=retain ? (Results.SelectedItem as FileHit)?.File : null;
        bool focused=Results.IsKeyboardFocusWithin;
        Results.ItemsSource=matches.Hits;
        Results.SelectedItem=previous==null ? matches.Hits.FirstOrDefault() :
            matches.Hits.FirstOrDefault(h=>h.File==previous);
        if (focused && Results.SelectedItem!=null) FocusResult();
    }

    private async void Search(bool force=false,bool background=false)
    {
        _job?.Cancel();
        _timer.Stop();
        _interrupted=false;
        if (!background)
        {
            Results.ItemsSource=null;
            ShowFile.IsEnabled=false;
            Status.ToolTip=null;
        }
        string text=Query.Text.Trim();
        Hint.Visibility=Query.Text.Length==0?Visibility.Visible:Visibility.Hidden;
        if (_closed || _private()) {Status.Text="Leave Private display to search.";return;}
        if (_scope.Roots.Length==0) {Status.Text="Choose folders to search names. You can enable contents for individual folders.";return;}
        bool names=TextOnly.IsChecked!=true;
        bool contents=(!names || Both.IsChecked==true) && ContentSearch.CanSearch(text);
        if (!names && !contents) {Status.Text="Enter a word or phrase to search inside files.";return;}
        if (!names && background) {Status.Text=SearchFeedback.RefreshText;return;}
        using var request=_job=new CancellationTokenSource();
        var token=request.Token;
        var scope=_scope;
        long started=Environment.TickCount64;
        bool Current()=>!token.IsCancellationRequested && !_closed && !_private() && ReferenceEquals(_scope,scope);
        try
        {
            if (!background) Status.Text="Checking selected folders…";
            if (!force && !background && text.Length>0) await Task.Delay(SearchFeedback.Delay(_cache),token);
            if (!Current()) return;
            var page=await _cache.FindAsync(scope,text,100,force,token,names);
            if (!Current()) return;
            _timer.Start();
            var matches=page.Matches;
            bool partial=page.Truncated || page.Skipped>0;
            string timing=names ? SearchFeedback.Timing(page.Engine,page.QueryMilliseconds) : "";
            string Summary()=>$"{matches.Hits.Count:N0} shown  ·  {page.Count:N0} indexed{timing}"+
                (partial?"  ·  Partial results":"");
            // Release usable filename results immediately. A watcher refresh
            // never grants a new document read, including in Both mode.
            Present(matches,background);
            Status.ToolTip=names ? SearchFeedback.TimingHint+"\nF5 to rebuild" : "F5 to rebuild";
            Status.Text=matches.Error ?? Summary();
            if (matches.Error!=null || !contents) return;
            if (background) { Status.Text+="  ·  "+SearchFeedback.RefreshText; return; }
            Status.Text=(names ? Summary()+"  ·  " : "")+"Searching contents…";
            long delay=SearchFeedback.ContentDelay-(Environment.TickCount64-started);
            if (!force && delay>0) await Task.Delay((int)delay,token);
            if (!Current()) return;
            var found=await _cache.FindContentsAsync(page,scope,text,100,token);
            if (!Current()) return;
            matches=FileResults.Combine(matches,found);
            partial|=found.Truncated || found.Skipped>0;
            Present(matches,true);
            Status.Text=found.Error ?? Summary()+(found.Inspected==1 ? "  ·  1 file read" : $"  ·  {found.Inspected:N0} files read");
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) when(FilesWindow.Expected(ex))
        {if(Current())Status.Text="Couldn’t search this location. Check the selected folders.";}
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
        // A name can be chosen before the contents pass finishes. Freeze
        // this exact row through revalidation. A new search invalidates it.
        if (_job!=null)
        {
            _job.Cancel();
            _timer.Start();
            Status.Text="Search paused · F5 to refresh";
        }
        ShowFile.IsEnabled=false;
        var scope=_scope;
        bool valid=false;
        try { valid=await Task.Run(()=>(!hit.InContents || scope.AllowsContent(hit.File.FullPath)) &&
            FileInventory.IsCurrent(hit.File,scope.Roots,scope.Excluded)).WaitAsync(TimeSpan.FromSeconds(8)); }
        catch(Exception ex) when(FilesWindow.Expected(ex)) { }
        finally { _checking=false; }
        if (_closed||_private())return;
        if (!ReferenceEquals(scope,_scope)||!ReferenceEquals(Results.SelectedItem,hit))
        { ShowFile.IsEnabled=Results.SelectedItem is FileHit; return; }
        if (!valid) {Status.Text="File changed or disappeared. Refresh to verify.";return;}
        _reveal(Path.GetDirectoryName(hit.File.FullPath)!,hit.File.FullPath);
        ShowFile.IsEnabled=true;
    }

    private void FocusResult()
    {
        if (Results.SelectedItem==null) return;
        Results.ScrollIntoView(Results.SelectedItem);
        Results.UpdateLayout();
        (Results.ItemContainerGenerator.ContainerFromIndex(Results.SelectedIndex) as ListBoxItem)?.Focus();
    }

    private void Keys(object sender,KeyEventArgs e)
    {
        if (e.Key==Key.Escape) Close();
        else if (e.Key==Key.F5 && !e.IsRepeat) Search(true);
        else if (e.Key==Key.Enter && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.ButtonBase && !e.IsRepeat) Reveal();
        else if (e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control) { Query.Focus();Query.SelectAll(); }
        else if (e.Key==Key.Down && Query.IsKeyboardFocused && Results.Items.Count>0)
        { Results.SelectedIndex=Math.Max(0,Results.SelectedIndex); FocusResult(); }
        else return;
        e.Handled=true;
    }
}
