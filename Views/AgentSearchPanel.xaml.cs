using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Daybreak;

internal partial class AgentSearchPanel : UserControl
{
    private readonly DispatcherTimer _watch=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(650)};
    private AgentSearchSession? _session;
    private TextBox _query=null!;
    private Action _expand=null!;
    private Action? _opened;
    private bool _full,_active,_privacy,_confirm;
    private CancellationTokenSource? _request;
    private ChatThread[]? _shown;
    private ChatHit? _reading;
    private string _filter="",_raw="";
    private Button _tab=null!;
    internal bool HasResults => Visibility==Visibility.Visible && Hits.Items.Count>0;
    internal Action? ResultsChanged { get; set; }

    internal void PositionPreview(bool onlyChats)
    {
        if (_full) return;
        Grid.SetRow(this,onlyChats?0:1);
        Grid.SetRowSpan(this,onlyChats?2:1);
        VerticalAlignment=onlyChats?VerticalAlignment.Top:VerticalAlignment.Stretch;
        if (onlyChats && Hits.SelectedIndex<0 && Hits.Items.Count>0) Hits.SelectedIndex=0;
    }

    public AgentSearchPanel()
    {
        Visibility=Visibility.Collapsed;
    }

    // Defer the message reader, filters and templates until the user actually
    // needs conversation search. Empty Start and tool searches stay cheap.
    private void EnsureReader()
    {
        if(Hits!=null)return;
        InitializeComponent();
        _tab=Every;
        SizeChanged+=(_,_)=>Adapt();
        _watch.Tick+=(_,_)=>Poll();
        PaintFilters();
    }

    private void Adapt()
    {
        if (!_full && Parent is Grid host && host.ActualHeight>0)
            Height=Math.Min(185,Math.Max(102,host.ActualHeight*.48));
        Status.Visibility=_full && ActualHeight>200 ? Visibility.Visible:Visibility.Collapsed;
        Filters.Children[1].Visibility=ActualHeight>285?Visibility.Visible:Visibility.Collapsed;
    }

    internal void Connect(AgentSearchSession session,TextBox query,Action expand,Action? opened)
    {
        _session=session; _query=query; _expand=expand; _opened=opened;
    }

    internal void Show(string scope,bool privacy,bool force=false)
    {
        if (_session==null) return;
        bool full=scope=="Chats";
        if (privacy || scope!="All" && !full || !full && (_query.Text.Trim().Length<2 || !_session.Enabled))
        {
            Stop();
            if (privacy) _session.Forget();
            if (!full) return;
        }
        EnsureReader();
        _privacy=privacy;
        _active=true;
        _full=full;
        _confirm=false;
        VerticalAlignment=VerticalAlignment.Stretch;
        Disable.Content="Turn off and clear";
        Grid.SetRow(this,full?0:1);
        Grid.SetRowSpan(this,full?2:1);
        Height=full ? double.NaN : 185;
        More.Visibility=full?Visibility.Collapsed:Visibility.Visible;
        Adapt();
        if (!full) { _filter="";_tab=Every;PaintFilters(); }
        _raw=_query.Text.Trim();
        CloseMessage();
        Cancel();
        Hits.ItemsSource=null;
        Visibility=full?Visibility.Visible:Visibility.Collapsed;
        Count.Text="";
        _shown=null;
        if (!privacy) _watch.Start();
        Poll(force);
    }

    private void Poll(bool force=false)
    {
        if (!_active || _session is not { } session) return;
        bool ready=!_privacy && session.Enabled && !session.Changing;
        Disable.Visibility=Filters.Visibility=ready && _full ? Visibility.Visible:Visibility.Collapsed;
        Enable.Visibility=!ready && !_privacy && !session.Changing ? Visibility.Visible:Visibility.Collapsed;
        if (!ready)
        {
            if (!_full) Visibility=Visibility.Collapsed;
            Cancel();
            Hits.ItemsSource=null;
            _shown=null;
            Welcome.Visibility=Visibility.Visible;
            Hits.Visibility=Visibility.Collapsed;
            Count.Text=Status.Text="";
            Title.Text=_privacy?"Private display is on":session.Changing?"Updating search…":"Search your Codex conversations";
            Help.Text=_privacy?"Turn off Private display in Agent Pulse to use conversation search." :
                session.Error ?? (session.Changing?"Please wait…":
                "Include all local chats, archives and subagent messages, even outside Agent Pulse. "+
                (session.Index.Temporary?"The index lasts for this shell session only.":
                    "Daybreak saves message positions locally. Turn search off here to remove them."));
            return;
        }
        session.Refresh(force);
        var index=session.Index;
        var state=index.Status;
        string status=session.Error ?? (session.Reading && state.Pending>0 ?
            $"Indexing · {state.Threads:N0} threads ready · {state.Pending:N0} sessions left" :
            $"{state.Threads:N0} threads · {state.Messages:N0} messages · Local Codex"+
            (state.Skipped>0 ? $" · {state.Skipped} unavailable" : ""));
        if (Status.Text!=status) Status.Text=status;
        if (_reading!=null || Hits.IsMouseCaptureWithin || ReferenceEquals(index.Threads,_shown)) return;
        _shown=index.Threads;
        Find(_shown);
    }

    private async void Find(ChatThread[] threads)
    {
        Cancel();
        using var request=_request=new CancellationTokenSource();
        var token=request.Token;
        string query=(_raw+" "+_filter).Trim();
        bool full=_full;
        try
        {
            if (query.Length>0) await Task.Delay(190,token);
            var result=await Task.Run(()=>
            {
                using var cpu=DaybreakCpu.Measure(CpuArea.Search);
                return AgentSearchQuery.Find(threads,query,full?100:2,token);
            },token);
            if (token.IsCancellationRequested || !_active || _session?.Enabled!=true || _reading!=null) return;
            var old=Hits.SelectedItem as ChatHit;
            Hits.ItemsSource=result.Hits;
            if (full && result.Hits.Length>0)
            {
                int n=Array.FindIndex(result.Hits,x=>old?.Id==x.Id && old.Line.Offset==x.Line.Offset);
                Hits.SelectedIndex=Math.Max(n,0);
                if (n<0) Hits.ScrollIntoView(Hits.SelectedItem);
            }
            Count.Text=result.Error!=null ? "" : full && result.Total>result.Hits.Length ?
                $"Top {result.Hits.Length} of {result.Total:N0}" : $"{result.Total:N0} found";
            if (!full) Visibility=result.Total>0?Visibility.Visible:Visibility.Collapsed;
            Hits.Visibility=result.Total>0?Visibility.Visible:Visibility.Collapsed;
            Welcome.Visibility=result.Total>0?Visibility.Collapsed:Visibility.Visible;
            if (!full) ResultsChanged?.Invoke();
            if (result.Total==0)
            {
                Title.Text=_session.Reading?"Reading conversations…":"No matching messages";
                Help.Text=result.Error ?? (_session.Reading ? "Results will appear as sessions are indexed." :
                    "Try fewer words, another filter or a shorter phrase. Use F5 to refresh.");
            }
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) when (ex is not OutOfMemoryException)
        { if (!token.IsCancellationRequested) Status.Text="Couldn’t search these messages. Try F5."; }
        finally { if (_request==request) _request=null; }
    }

    private void Cancel() { _request?.Cancel();_request=null; }

    internal void Stop()
    {
        if(Hits==null)return;
        if (_active) _session?.Release();
        _watch.Stop();
        _active=false;
        Cancel();
        _shown=null;
        _filter=_raw="";
        _tab=Every;
        PaintFilters();
        CloseMessage();
        Hits.ItemsSource=null;
        Visibility=Visibility.Collapsed;
    }

    private async void EnableClick(object sender,RoutedEventArgs e) => await Change(true);
    private async void DisableClick(object sender,RoutedEventArgs e)
    {
        if (!_confirm)
        {
            _confirm=true;
            Disable.Content="Confirm removal";
            Status.ToolTip="This removes only the local message positions.";
            return;
        }
        await Change(false);
    }
    private async Task Change(bool enable)
    {
        if (_session==null || _privacy || _session.Changing) return;
        var task=_session.Configure(enable);
        Poll();
        await task;
        if (_active) { Show(_full?"Chats":"All",_privacy,true);_query.Focus(); }
    }

    private void FilterClick(object sender,RoutedEventArgs e)
    {
        _tab=(Button)sender;
        _filter=_tab.Tag as string ?? "";
        PaintFilters();
        Show("Chats",_privacy);
        _query.Focus();
    }
    private void PaintFilters()
    {
        foreach (var button in ((Panel)Every.Parent).Children.OfType<Button>())
        {
            bool selected=button==_tab;
            button.Background=selected?Theme.Accent:Theme.Soft;
            button.Foreground=selected?Theme.AccentInk:Theme.Ink;
            AutomationProperties.SetItemStatus(button,selected?"Selected":"");
        }
    }

    private void MoreClick(object sender,RoutedEventArgs e)=>_expand();
    private void HitClick(object sender,RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ChatHit hit } && Hits.Items.Contains(hit)) ReadMessage(hit);
    }
    private void ReadMessage(ChatHit hit)
    {
        if (_privacy || !_active || _session?.Enabled!=true) return;
        if (!_full) _expand();
        Cancel();
        _reading=hit;
        Conversation.Text=hit.Title;
        Meta.Text=hit.Detail;
        Passage.Text=hit.Line.Text;
        Open.Content=_opened==null?"Copy Codex link":"Open in Codex ↗";
        Listing.Visibility=Visibility.Collapsed;
        Reading.Visibility=Visibility.Visible;
        Passage.UpdateLayout();
        Passage.Select(hit.Position,hit.Length);
        int line=Passage.GetLineIndexFromCharacterIndex(hit.Position);
        if (line>=0) Passage.ScrollToLine(Math.Max(0,line-2));
        Back.Focus();
    }

    private void OpenClick(object sender,RoutedEventArgs e)
    {
        if (_reading is not { } hit || _privacy || _session?.Enabled!=true ||
            AgentEntry.ConversationUrl(hit.Id) is not string url) return;
        if (_opened!=null)
        {
            if (CodexLink.Open(hit.Id)) _opened();
            return;
        }
        try { Clipboard.SetText(url); Open.Content="Link copied"; }
        catch(System.Runtime.InteropServices.COMException) { Open.Content="Retry copy"; }
    }
    private void CloseMessage()
    {
        _reading=null;
        Conversation.Text=Meta.Text=Passage.Text="";
        Reading.Visibility=Visibility.Collapsed;
        Listing.Visibility=Visibility.Visible;
    }
    private void BackClick(object sender,RoutedEventArgs e)
    {
        CloseMessage();
        if (Hits.Items.Count==0) _shown=null;
        Poll();
        _query.Focus();
    }

    internal bool Navigate(KeyEventArgs args)
    {
        if (!_active || !_full && Hits.SelectedIndex<0 || _privacy) return false;
        if (args.Key==Key.Escape && _reading!=null) { BackClick(this,args); return true; }
        if (!_query.IsKeyboardFocused || _reading!=null || _session?.Enabled!=true) return false;
        if (args.Key==Key.Enter && Hits.SelectedItem is ChatHit hit)
        {
            if(!args.IsRepeat) ReadMessage(hit);
            return true;
        }
        if (args.Key is Key.Up or Key.Down or Key.PageDown or Key.PageUp && Hits.Items.Count>0)
        {
            int delta=args.Key is Key.Up or Key.Down ? 1 : Math.Max(1,(int)(Hits.ActualHeight/70));
            Hits.SelectedIndex=Math.Clamp(Hits.SelectedIndex+(args.Key is Key.Up or Key.PageUp?-delta:delta),0,Hits.Items.Count-1);
            Hits.ScrollIntoView(Hits.SelectedItem);
            return true;
        }
        return false;
    }
}
