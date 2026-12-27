using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class BriefingWindow : Window
{
    private sealed record Card(BriefingRow Item,bool Shell)
    {
        public string Title => Item.Name;
        public string Detail => Item.Detail;
        public Visibility Details => Detail.Length==0 ? Visibility.Collapsed : Visibility.Visible;
        public string Time => Item.At?.ToLocalTime().ToString("d MMM  HH:mm") ?? "";
        public string Label => Item.Label+"   ·   "+Item.Source+
            (Item.Finished>1 || Item.Finished==1 && Item.Label is not ("Completed" or "Earlier completion")
                ? Item.Finished==1 ? "   ·   1 completion" : $"   ·   {Item.Finished} completions" : "");
        public Brush Colour => Item.Kind switch
        {
            "Decision"=>Theme.Warning, "Error"=>Theme.Danger, "Review"=>Theme.Positive,
            _=>Item.Finished>0 ? Theme.Positive : Theme.Accent
        };
        public Visibility HasRequest => Item.Request==null ? Visibility.Collapsed : Visibility.Visible;
        public string Action => Item.Kind switch
        {
            "Decision" when Item.Request?.PermissionId!=null => "Review permission",
            "Decision" when Item.Request?.Delivery!=ReplyState.None => "Check delivery",
            "Decision" when Item.Request?.QuestionKey!=null => "View question",
            "Decision"=>"View request", "Error"=>"View error", _=>"Review report"
        };
        public string Resume => Shell ? "Show in Pulse" : Item.Codex ? "Open in Codex ↗" : "Show in Activity";
        public string ActionName => Action+" · "+Title;
        public string ResumeName => Resume+" · "+Title;
    }

    private readonly bool _shell;
    private readonly BriefingHistory _history;
    private readonly Func<BriefingRange,DailyBriefing> _read;
    private readonly Func<string?> _context;
    private readonly Action<string> _open;
    private readonly Action _refresh, _changed;
    private readonly Func<BriefingRow,bool,bool> _navigate;
    private readonly Dictionary<BriefingRange,Button> _ranges=[];
    private readonly Dictionary<string,(Button Choice, TextBlock Value, TextBlock Name)> _filters=[];
    private string _filter="Overview";
    private BriefingRange _range;
    private Card[] _cards=[];
    private string? _message;
    private bool _closed;
    internal DailyBriefing Report { get; private set; } = null!;

    internal BriefingWindow(bool shell, BriefingHistory history, Func<BriefingRange,DailyBriefing> read,
        Func<string?> context,Action<string> open,Func<BriefingRow,bool,bool> navigate,Action refresh,Action changed)
    {
        (_shell,_history,_read,_context,_open,_navigate,_refresh,_changed)=(shell,history,read,context,open,navigate,refresh,changed);
        InitializeComponent();
        var area=SystemParameters.WorkArea;
        MinWidth=Math.Min(MinWidth,area.Width);
        MinHeight=Math.Min(MinHeight,area.Height);
        Width=Math.Min(Width,area.Width);
        Height=Math.Min(Height,area.Height);
        foreach (var (key,title) in new[]{(BriefingRange.Since,"Since catch-up"),(BriefingRange.Overnight,"Overnight"),
            (BriefingRange.Day,"24 hours"),(BriefingRange.Week,"7 days")})
        {
            var b = new Button { Content=title,Style=(Style)FindResource("Action"), Padding=new Thickness(10,6,10,6),
                Margin=new Thickness(0,0,3,2), ToolTip=key==BriefingRange.Overnight ? "Since the most recent 6 pm, local time" :
                key==BriefingRange.Since ? "Since Mark caught up, or 24 hours on the first visit" : "Observed activity in the last "+title };
            b.Click+=(_,_)=> { _range=key; _message=null; _filter="Overview"; Update(true); };
            _ranges.Add(key,b);
            Ranges.Children.Add(b);
        }
        foreach (var label in new[]{"Overview","Decisions","Errors","To review","Updated","Running"})
        {
            var number=new TextBlock { FontSize=21,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Center };
            var text=new TextBlock { Text=label,FontSize=13,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Center };
            var button=new Button { Style=(Style)FindResource("Flat"),BorderThickness=new Thickness(1),
                Margin=new Thickness(3,0,3,0),Padding=new Thickness(3,6,3,7),
                Content=new Viewbox { StretchDirection=StretchDirection.DownOnly,
                    Child=new StackPanel {Children={number,text}} } };
            button.Click+=(_,_)=>{ _filter=label;_message=null;Update(true); };
            _filters[label]=(button,number,text);
            Filters.Children.Add(button);
        }
        SizeChanged+=(_,_)=>Adapt();
        Activated+=(_,_)=>Update();
        Closed+=(_,_)=>_closed=true;
        Update(true);
    }

    private void Adapt()
    {
        double width=ActualWidth>0 ? ActualWidth : Width;
        double height=ActualHeight>0 ? ActualHeight : Height;
        bool compact=height<540 || width<600;
        bool tiny=height<490;
        bool narrow=width<530;
        Summary.Visibility=tiny ? Visibility.Collapsed:Visibility.Visible;
        PeriodControls.Margin=compact ? new Thickness(12,6,7,1) : new Thickness(16,12,16,4);
        Mark.Padding=new Thickness(narrow?7:12,7,narrow?7:12,7);
        Refresh.Padding=new Thickness(narrow?5:10,7,narrow?5:10,7);
        Hero.Padding=new Thickness(19,compact?8:16,19,compact?8:16);
        Sunrise.Visibility=compact ? Visibility.Collapsed:Visibility.Visible;
        Intro.Margin=new Thickness(0,0,compact?0:176,0);
        Today.Visibility=tiny ? Visibility.Collapsed : Visibility.Visible;
        Continue.MaxWidth=Math.Min(342,Math.Max(120,width-60));
        Context.Visibility=width<665 && Continue.Visibility==Visibility.Visible ? Visibility.Collapsed:Visibility.Visible;
        ResumeBar.Visibility=tiny || (string.IsNullOrEmpty(Context.Text) && Continue.Visibility!=Visibility.Visible)
            ? Visibility.Collapsed : Visibility.Visible;
        Filters.Height=compact ? 48 : 62;
        foreach (var pair in _ranges)
        {
            pair.Value.Padding=new Thickness(narrow?5:10,6,narrow?5:10,6);
            pair.Value.FontSize=narrow ? 12 : 13;
            pair.Value.Content = pair.Key switch
            {
                BriefingRange.Since => compact || _history.Since==null ? "Latest" : "Since last check",
                BriefingRange.Day => compact ? "24h" : "24 hours",
                BriefingRange.Week => compact ? "7d" : "7 days", _=>"Overnight"
            };
        }
    }

    private static string Count(int n,string noun) => $"{n:N0} {noun}"+(n==1?"":"s");
    private static string Lead(DailyBriefing report)
    {
        if (report.Private) return "Private display · Only counts are visible";
        if (report.Selected==0) return "Connect the agents and tasks you want to follow.";
        if (report.Checked==default) return "Checking local sources…";
        string lead=report.Decisions>0 ? Count(report.Decisions,"decision")+" pending" :
            report.Errors>0 ? Count(report.Errors,"error")+" to investigate" :
            report.Reviews>0 ? Count(report.Reviews,"report")+" ready to review" :
            report.Warning!=null ? "Partial status" : "Nothing needs your attention";
        if (report.Decisions>0 && report.Errors>0) lead+="   ·   "+Count(report.Errors,"error");
        return lead+"   ·   "+Count(report.Finished,"task")+" finished";
    }

    internal void Update(bool reset=false)
    {
        if (_closed) return;
        var d=Report=_read(_range);
        if (d.Private) { _message=null; _filter="Overview"; }
        Today.Text=(d.Checked==default ? DateTime.Now : d.Checked.LocalDateTime).ToString("dddd, d MMMM").ToUpperInvariant();
        Summary.Text=Lead(d);
        Context.Text=d.Private?"":_context()??"";
        Continue.Visibility=d.Resume!=null ? Visibility.Visible:Visibility.Collapsed;
        ContinueLabel.Text=d.Resume==null ? "" : "Resume   "+d.Resume.Name+"  ↗";
        Continue.ToolTip=d.Resume is { } target ? new Card(target,_shell).Resume+" · "+target.Name : null;
        AutomationProperties.SetName(Continue,ContinueLabel.Text);
        Adapt();
        bool ready=!d.Private && d.Checked!=default && d.Selected>0;
        foreach (var (key,b) in _ranges)
        {
            b.IsEnabled=ready;
            b.Background=key==_range ? Theme.Soft : Brushes.Transparent;
            b.Foreground=key==_range ? Theme.Ink : Theme.Muted;
            AutomationProperties.SetItemStatus(b,key==_range ? "Selected":"");
        }
        Period.Text=ready ? $"From {d.From.ToLocalTime():d MMM HH:mm}   ·   Checked {d.Checked.ToLocalTime():HH:mm}   ·   "+
            Count(d.Selected,"source") : d.Private ? "History paused" : "Local sources";
        Period.ToolTip=ready ? "Progress follows the selected period. Pending items and running work always reflect current status." : null;
        Reset.Visibility=_history.Since!=null && ready ? Visibility.Visible : Visibility.Collapsed;
        Mark.IsEnabled=d.CanMark && _range==BriefingRange.Since && _filter=="Overview";
        Mark.ToolTip=Mark.IsEnabled ? "Set the checkpoint to the reading shown here. Pending items stay open." :
            "Only available from the latest overview with new updates and complete source status.";
        Notice.Text=d.Warning??_message??"";
        Notice.ToolTip=Notice.Text;
        Notice.Foreground=d.Warning!=null?Theme.Warning:Theme.Positive;
        Notice.Visibility=Notice.Text.Length==0 ? Visibility.Collapsed:Visibility.Visible;
        foreach (var (label,(choice,value,name)) in _filters)
        {
            bool selected=_filter==label;
            value.Text=label switch
            {
                "Decisions"=>d.Decisions.ToString(), "Errors"=>d.Errors.ToString(), "To review"=>d.Reviews.ToString(),
                "Updated"=>d.Private ? "–" : d.Changed.ToString(), "Running"=>d.Active.ToString(), _=>"\uECA5"
            };
            if(label=="Overview") value.FontFamily=new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            choice.IsEnabled=!d.Private;
            choice.Background=selected ? Theme.Accent : Theme.Card;
            choice.BorderBrush=selected ? Theme.Accent : Theme.Line;
            value.Foreground=selected ? Theme.AccentInk : label switch
            {
                "Errors" when d.Errors>0 => Theme.Danger, "Decisions" when d.Decisions>0 => Theme.Warning,
                "To review" or "Running" => Theme.Positive, _=>Theme.Ink
            };
            name.Foreground=selected ? Theme.AccentInk : Theme.Muted;
            AutomationProperties.SetName(choice,label=="Overview" ? label : label+" · "+value.Text);
            AutomationProperties.SetItemStatus(choice,selected?"Selected":"");
        }
        var items=_filter switch
        {
            "Decisions"=>d.Pending.Where(i=>i.Kind=="Decision"),
            "Errors"=>d.Pending.Where(i=>i.Kind=="Error"),
            "To review"=>d.Pending.Where(i=>i.Kind=="Review"),
            "Updated"=>d.Updates, "Running"=>d.Running, _=>d.Overview()
        };
        var list=items.Select(r=>new Card(r,_shell)).ToArray();
        if (reset || !_cards.SequenceEqual(list))
        {
            var previous=Feed.SelectedItem as Card;
            _cards=list;
            Feed.ItemsSource=list;
            if (reset && list.Length>0) Feed.ScrollIntoView(list[0]);
            else if (previous!=null) Feed.SelectedItem=list.FirstOrDefault(r=>r==previous);
        }
        Blank.Visibility=_cards.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        Connect.Visibility=!d.Private && (d.Selected==0 || d.Warning!=null) ? Visibility.Visible:Visibility.Collapsed;
        (EmptyTitle.Text,EmptyText.Text)=d.Private ? ("Private display","Turn off private display to see individual updates.") :
            d.Selected==0 ? ("Choose what to follow","Select Codex threads, Claude Code, VS Code or local feeds.") :
            !ready ? ("Checking activity…","Waiting for the first local reading.") :
            _filter!="Overview" ? ("Nothing in this view","Select Overview to see other work.") :
            d.Warning!=null ? ("Status incomplete","Check the selected sources in Agent Pulse.") :
            ("You’re caught up","New updates will appear here as your sources report progress.");
    }

    private void MarkClick(object sender,RoutedEventArgs e)
    {
        if (_closed || !Mark.IsEnabled || !Report.CanMark) return;
        var through=Report.Checked;
        _message=_history.Mark(through) ? $"Caught up through {through.ToLocalTime():HH:mm}. Pending items stay open." :
            "Couldn’t set the checkpoint.";
        _changed();
        Update(true);
    }

    private void ResetClick(object sender,RoutedEventArgs e)
    {
        if (_closed || Report.Private || _history.Since==null) return;
        _message=_history.Reset() ? "Checkpoint cleared. Showing the last 24 hours." : "Couldn’t reset the checkpoint.";
        _range=BriefingRange.Since;
        _filter="Overview";
        _changed();
        Update(true);
    }

    private void RefreshClick(object sender,RoutedEventArgs e) { if (!_closed) _refresh(); }
    private void DoneClick(object sender,RoutedEventArgs e) => Close();
    private void CommandClick(object sender,RoutedEventArgs e)
    {
        if (!_closed && sender is Button {Tag:string key}) _open(key);
    }
    private void ActionClick(object sender,RoutedEventArgs e) => Navigate(sender,true);
    private void ResumeClick(object sender,RoutedEventArgs e) => Navigate(sender,false);
    private void ContinueClick(object sender,RoutedEventArgs e)
    {
        if (_closed || Report.Private || Report.Resume is not { } resume) return;
        if (!_navigate(resume,false)) { _message="Couldn’t reopen that source. Refresh and try again."; Update(); }
    }
    private void Navigate(object sender,bool request)
    {
        if (_closed || Report.Private || sender is not Button {DataContext:Card row} || !_cards.Contains(row)) return;
        if (!_navigate(row.Item,request))
        {
            _message="That item changed or could not be opened. Refresh and try again.";
            Update();
        }
    }
    private void Keys(object sender,KeyEventArgs e)
    {
        if (e.Key==Key.Escape) { e.Handled=true; Close(); }
        else if (e.Key==Key.F5) { e.Handled=true; if(!e.IsRepeat) _refresh(); }
    }
}
