using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;

namespace Daybreak;

// One instance per real desktop. An embedded preview may watch its own
// selection but never participates in the sign-in desktop's approval pipe.
internal sealed class AgentConnections : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Action _read, _refresh;
    private readonly Func<bool> _active;
    private readonly bool _interactive;
    private readonly AgentWatch _watch;
    private readonly DecisionQueue _queue;
    private DecisionPipe? _pipe;
    private Profile _profile=new();
    private PulseSnapshot _snapshot=new([],default,null);
    private bool _codex,_claude,_reviewing;
    private volatile bool _closed;
    private int _queued;
    private bool CanReview => !_closed && _interactive && !_profile.PulsePrivate && _active();

    internal AgentConnections(Dispatcher dispatcher,Action read,Action refresh,bool interactive,Func<bool> active)
    {
        (_dispatcher,_read,_refresh,_interactive,_active)=(dispatcher,read,refresh,interactive,active);
        _watch=new AgentWatch(Signal);
        _queue=new DecisionQueue(()=> Post(_refresh));
    }

    private void Post(Action action)
    {
        if (!_closed && !_dispatcher.HasShutdownStarted)
            _dispatcher.InvokeAsync(()=>{ if (!_closed) action(); });
    }

    private void Signal()
    {
        if (Interlocked.Exchange(ref _queued,1)!=0) return;
        Post(()=>
        {
            Interlocked.Exchange(ref _queued,0);
            if (!_profile.PulsePrivate && _profile.PulseThreads.Length>0) _read();
        });
    }

    internal void Prepare(AgentProviders source) => _watch.Prepare(source);

    internal void Configure(Profile profile)
    {
        if (_closed) return;
        _profile=profile;
        _snapshot=new([],default,null);
        _watch.Configure(profile.PulseThreads,profile.PulsePrivate);
        _queue.Clear();
        Reload();
    }

    private static DecisionHookSettings Settings(string provider) =>
        new(provider,Environment.ProcessPath??throw new InvalidDataException());

    private bool Enabled(string provider)
    {
        if (!_interactive || _profile.PulsePrivate) return false;
        try {return Settings(provider).Installed();}
        catch(Exception e) when(e is not OutOfMemoryException) {return false;}
    }

    private void Reload()
    {
        _codex=_profile.PulseThreads.Any(id=>AgentEntry.ConversationUrl(id)!=null) && Enabled("codex");
        _claude=_profile.PulseThreads.Any(id=>id.StartsWith("claude:",StringComparison.Ordinal)) && Enabled("claude");
        _queue.Configure(_profile,_snapshot,_codex,_claude);
        if (_codex || _claude)
        {
            if (_pipe?.Running!=true)
            {
                _pipe?.Dispose();
                _pipe=new DecisionPipe(_queue.Offer);
            }
        }
        else { _pipe?.Dispose(); _pipe=null; }
    }

    internal AttentionSnapshot Include(AttentionSnapshot inbox,PulseSnapshot current)
    {
        _snapshot=current;
        if (_closed || _profile.PulsePrivate || _pipe==null) return inbox;
        _queue.Configure(_profile,current,_codex,_claude);
        return _queue.Include(inbox);
    }

    internal void Review(AttentionDetails owner,AttentionItem item)
    {
        if (_reviewing || !owner.IsVisible || !CanReview || item.PermissionId is not {} id ||
            _queue.Inspect(id) is not {} prompt) return;
        _reviewing=true;
        bool decided=false;
        try
        {
            int Remaining() => CanReview ? _queue.Seconds(id) : 0;
            bool Decide(string choice)
            {
                if (Remaining()<=0 || !Enabled(prompt.Provider) || _queue.Inspect(id)!=prompt) return false;
                return decided=_queue.Respond(id,choice);
            }
            if (Enabled(prompt.Provider))
                new PermissionReview(owner,prompt,item.Agent.Name,Remaining,Decide).ShowDialog();
            owner.ReplyStatus(decided ? "Decision returned to the waiting hook. Check the provider for the outcome." :
                "No decision sent. Check the original provider.");
        }
        finally
        {
            if (!decided) _queue.Respond(id,"");
            _reviewing=false;
            _refresh();
        }
    }

    internal string Status => _profile.PulsePrivate ? "Private display · Events paused" :
        _watch.Running ? (_watch.Partial ? "Live + scheduled checks" : "Live updates") : "Scheduled checks";

    internal void Show(Window? owner)
    {
        if (_closed) return;
        Reload();
        var area=SystemParameters.WorkArea;
        var view=new Window { Title="Agent connections · Harten Daybreak", Width=Math.Min(636,area.Width),
            Height=Math.Min(588,area.Height),MinWidth=Math.Min(380,area.Width),MinHeight=Math.Min(320,area.Height),
            FontFamily=new FontFamily("Segoe UI"),FontSize=14, Background=Theme.Surface,Foreground=Theme.Ink,
            WindowStartupLocation=WindowStartupLocation.CenterScreen,UseLayoutRounding=true };
        if (owner?.IsVisible==true) { view.Owner=owner; view.WindowStartupLocation=WindowStartupLocation.CenterOwner; }
        var root=new StackPanel{Margin=new Thickness(22,18,22,18)};
        view.Content=new ScrollViewer{Content=root,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        TextBlock Text(string s,bool heading=false) => new() {Text=s,TextWrapping=TextWrapping.Wrap,
            Foreground=heading?Theme.Ink:Theme.Muted,FontWeight=heading?FontWeights.SemiBold:FontWeights.Normal,
            FontSize=heading?17:14,Margin=new Thickness(0,0,0,6)};
        var title=Text("Agent connections",true);
        title.FontSize=24;
        root.Children.Add(title);
        root.Children.Add(Text(Status+"   ·   "+_profile.PulseThreads.Length+" selected sources"));
        root.Children.Add(Text("Selected Codex and Claude Code sessions update when local files change. Scheduled checks still run. Select sessions in Agent Pulse."));
        root.Children.Add(Text("Permission requests",true));
        root.Children.Add(Text("Optional hooks let you review supported requests in My Attention. Daybreak waits up to 60 seconds for an explicit choice. Unselected sessions and unsupported requests stay with the provider."));
        void Provider(string id,string name,string instructions)
        {
            var box=new StackPanel{Margin=new Thickness(14,12,14,11)};
            var head=new DockPanel();
            var action=new Button{Style=(Style)view.FindResource("Pill"),Padding=new Thickness(13,7,13,7)};
            DockPanel.SetDock(action,Dock.Right);
            head.Children.Add(action);
            var label=Text(name,true);
            label.VerticalAlignment=VerticalAlignment.Center;
            head.Children.Add(label);
            box.Children.Add(head);
            var message=Text("");
            message.Margin=new Thickness(0,7,0,1);
            AutomationProperties.SetLiveSetting(message,AutomationLiveSetting.Polite);
            box.Children.Add(message);
            root.Children.Add(new Border {Child=box,CornerRadius=new CornerRadius(10),Background=Theme.Card,
                BorderThickness=new Thickness(1),BorderBrush=Theme.Line,Margin=new Thickness(0,6,0,5)});
            bool installed=false;
            DecisionHookSettings? config=null;
            void ShowState()
            {
                if (!_interactive || _profile.PulsePrivate)
                {
                    action.Visibility=Visibility.Collapsed;
                    message.Text=_interactive ? "Leave private display to manage hooks." :
                        "Connect from Command Centre or the independent sign-in shell.";
                    return;
                }
                try
                {
                    config=Settings(id);
                    installed=config.Installed();
                    var caption=(installed?"Disconnect ":"Connect ")+name;
                    action.Content=caption;
                    AutomationProperties.SetName(action,caption);
                    var selected=id=="codex" ? _profile.PulseThreads.Any(k=>AgentEntry.ConversationUrl(k)!=null) :
                        _profile.PulseThreads.Any(k=>k.StartsWith("claude:",StringComparison.Ordinal));
                    message.Text=installed ? (selected ? _pipe?.Running==true ? "Listening. " : "Hook installed. Listener unavailable. " :
                        "Hook installed. Choose a session in Agent Pulse. ")+instructions :
                        "Off. Adds one PermissionRequest hook to your user settings. "+instructions;
                    action.ToolTip=config.PathName;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    action.Content="Unavailable";
                    action.IsEnabled=false;
                    message.Text="Check the provider’s existing hook settings and the installed Daybreak path. No file was replaced.";
                }
            }
            action.Click+=(_,_)=>{
                if (!CanReview || config==null) return;
                string effect=installed ? "Remove this Daybreak hook? Other settings stay in place." :
                    "Add a PermissionRequest hook for this account? It starts the Daybreak executable below when "+name+
                    " requests permission. You can disconnect here at any time.";
                if (MessageBox.Show(view,effect+"\n\n"+config.PathName+"\n\n"+Environment.ProcessPath+
                    "\n\n"+instructions,name+" · Agent connections",MessageBoxButton.YesNo,MessageBoxImage.Question,
                    MessageBoxResult.No)!=MessageBoxResult.Yes || !CanReview) return;
                try
                {
                    if (installed) config.Disable(); else config.Enable();
                    Reload();
                    _refresh();
                    ShowState();
                }
                catch(Exception ex) when(ex is not OutOfMemoryException)
                {
                    message.Text="The change couldn’t be verified. Reopen Agent connections and check the provider settings.";
                    action.IsEnabled=false;
                }
            };
            ShowState();
        }
        Provider("codex","Codex","Review and trust the Daybreak entry in /hooks before use.");
        Provider("claude","Claude Code","Restart Claude Code and check /hooks before use.");
        root.Children.Add(Text("Disconnect before moving the executable. Daybreak cannot grant permanent access. Check decisions in the provider if another hook or policy is involved."));
        var done=new Button{Style=(Style)view.FindResource("Pill"),Content="Done",IsCancel=true,
            HorizontalAlignment=HorizontalAlignment.Right,Background=Theme.Accent,Foreground=Theme.AccentInk};
        root.Children.Add(done);
        view.ShowDialog();
        _refresh();
    }

    public void Dispose()
    {
        _closed=true;
        _watch.Dispose();
        _queue.Clear();
        _pipe?.Dispose();
    }
}
