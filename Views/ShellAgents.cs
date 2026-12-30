using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class ShellHome
{
    private readonly AttentionInbox _shellInbox = new(null);
    private CodexRail? _agentRail;
    private Window? _agentWindow;
    private Thickness _beforeRail;
    private bool _sidebarLeft;
    private bool _choosingAgents;
    private AgentConnections? _shellConnections;
    private ReplyLedger? _shellReplies;
    private bool _sendingAnswer;
    private AgentConnections ShellConnections=>_shellConnections??=new AgentConnections(Dispatcher,
        OnShellSignal,UpdateShellInbox,_replacement,()=>ReplacementActive);

    internal bool AgentSidebarVisible => _agentRail != null;
    internal double AgentInset => _agentRail?.Width ?? 0;
    private double LeftAgentInset => _sidebarLeft ? AgentInset : 0;
    internal Profile ShellAgentProfile { get; private set; } = new();
    internal PulseSnapshot ShellPulseSnapshot { get; private set; } = new([],default,null);
    internal AttentionSnapshot ShellAttentionSnapshot { get; private set; } = AttentionSnapshot.Empty;
    internal int ShellAttentionCount => ShellAttentionSnapshot.Items.Count;

    private void ConfigureShellAgents(string[] selection,bool privacy)
    {
        bool changedPrivacy = privacy != _shellEvents.Private;
        if (privacy && changedPrivacy)
        {
            CloseStart();
            _chatSession?.Forget();
        }
        _selection = selection;
        if (!_shellEvents.Configure(selection,privacy)) return;
        _shellBriefing.Configure(selection,privacy);

        // A private window has no row controls. Destroy any open or minimised
        // non-private views before displaying a new selection or its counts.
        bool pulseOpen = false, attentionOpen = false;
        if (changedPrivacy)
        {
            if (Tool("pulse") is PulseDetails pulse)
            {
                pulseOpen = pulse.IsVisible;
                pulse.Close();
            }
            if (Tool("attention") is AttentionDetails attention)
            {
                attentionOpen = attention.IsVisible;
                attention.Close();
            }
        }
        _feed.ClearActivity();
        ShellAgentProfile = new Profile { CommandCentre=true, PulseThreads=selection, PulsePrivate=privacy };
        _shellConnections?.Configure(ShellAgentProfile);
        ShellPulseSnapshot = new([],default,null);
        if (changedPrivacy) ShellPrivacyChanged(privacy);
        (Tool("activity") as ActivityWindow)?.Update(true);
        UpdateShellInbox();
        if (pulseOpen) OpenTool("pulse");
        if (attentionOpen) OpenTool("attention");
    }

    private void ObserveShellAgents(PulseSnapshot snapshot)
    {
        _shellBriefing.Observe(snapshot);
        ActivityDelivery.Accept(_shellEvents,snapshot,_feed,Tool("activity") as ActivityWindow);
        // The registry also redacts questions. Use those markers to preserve
        // the decision count, even if the agent has continued to work.
        ShellPulseSnapshot = snapshot;
        UpdateShellInbox();
    }

    private void UpdateShellInbox()
    {
        var profile = ShellAgentProfile;
        var snapshot = ShellPulseSnapshot;
        ShellAttentionSnapshot = _shellInbox.Build(snapshot,profile);
        if (_replacement && !profile.PulsePrivate && ShellAttentionSnapshot.Items.Any(i=>i.CanAnswer))
            ShellAttentionSnapshot=App.ApplyReplyStatus(ShellAttentionSnapshot,_shellReplies??=new ReplyLedger(Profile.Folder));
        ShellAttentionSnapshot=_shellConnections?.Include(ShellAttentionSnapshot,snapshot)??ShellAttentionSnapshot;
        RefreshShellBriefing();
        _feed.Observe(ShellAttentionSnapshot,profile,snapshot);
        (Tool("pulse") as PulseDetails)?.Update(snapshot);
        if (Tool("attention") is AttentionDetails inbox)
        {
            inbox.Update(ShellAttentionSnapshot);
            if (inbox.IsActive && inbox.ShowingAll) _feed.MarkAttentionRead();
        }
        _agentRail?.Update(profile,snapshot);
        _agentRail?.UpdateAttention(ShellAttentionSnapshot);
        SyncSummary();
        RefreshProjectAgents();
    }

    internal Window CreatePulseWindow()
    {
        PulseDetails? view = null;
        view = new PulseDetails(null,_shellEvents.Private,() => PickAgents(view!),
            activity: () => OpenTool("activity"), attention: () => OpenTool("attention"),shell:true);
        view.Update(ShellPulseSnapshot);
        return view;
    }

    private async void PickAgents(Window owner)
    {
        try { await SelectShellSources(owner,false); }
        catch (Exception ex) when (FilesWindow.Expected(ex))
        { if (!_closing) ShowAppNotice("Unable to discover local sources. Retry from Agent Pulse."); }
    }

    internal Window CreateAttentionWindow()
    {
        var view = new AttentionDetails(null,_shellEvents.Private,shell:true,liveShell:_replacement);
        view.ReviewPermission=item=>ShellConnections.Review(view,item);
        view.OpenConnections=()=>ShellConnections.Show(view);
        bool Current() => !_closing && Tool("attention") == view && view.IsVisible && !_shellEvents.Private;
        view.MarkReviewed = item =>
        {
            if (!Current() || !_shellInbox.Mark(ShellAttentionSnapshot,item,false)) return;
            UpdateShellInbox();
            view.ReplyStatus("Reviewed for this shell session.");
        };
        view.UndoReview = () =>
        {
            if (!Current()) return;
            _shellInbox.Undo(false);
            UpdateShellInbox();
            view.ReplyStatus("Review undone.");
        };
        view.AlreadyAnswered = item =>
        {
            if (!Current() || !_shellInbox.AlreadyAnswered(ShellAttentionSnapshot,item,false)) return;
            UpdateShellInbox();
            view.ReplyStatus("Hidden for this shell session. Nothing was sent to Codex.");
        };
        view.RestoreAnswered = key =>
        {
            if (!Current() || !_shellInbox.RestoreAnswered(ShellAttentionSnapshot,key,false)) return;
            UpdateShellInbox();
            view.ReplyStatus("Question restored.");
        };
        view.AnswerRequested = async item =>
        {
            if (!Current() || !item.CanAnswer || !ShellAttentionSnapshot.Items.Contains(item)) return;
            if (_replacement)
            {
                if (_sendingAnswer || !ReplacementActive || _shellReplies is not {ReadOnly:false} ledger) return;
                _sendingAnswer=true;
                try
                {
                    await App.DeliverAnswer(item,view,ShellAgentProfile,null,ledger,
                        ()=>ReplacementActive && Current() && ShellAttentionSnapshot.Items.Contains(item));
                }
                finally
                {
                    _sendingAnswer=false;
                    if (!_closing) { UpdateShellInbox(); ReadShellActivity(); }
                }
                return;
            }
            var draft = new ShellReplyDraft(view,item);
            if (draft.ShowDialog() == true && Current())
                view.ReplyStatus("Draft copied. Send it in Codex to answer the question.");
        };
        view.OpenPulse = () => OpenTool("pulse");
        view.Activated += (_,_) => { if (view.ShowingAll) _feed.MarkAttentionRead(); };
        view.Update(ShellAttentionSnapshot);
        return view;
    }

    internal void ToggleAgentSidebar()
    {
        if (_closing) return;
        CloseStart();
        CloseTray();
        if (_agentRail == null)
        {
            var rail = _agentRail = new CodexRail(shell:true);
            rail.InvokeCommand += AgentCommand;
            rail.Update(ShellAgentProfile,ShellPulseSnapshot);
            rail.UpdateAttention(ShellAttentionSnapshot);
            _beforeRail = Desktop.Margin;
            var move = new MenuItem { Header = _sidebarLeft ? "Move to right edge" : "Move to left edge" };
            move.Click += (_, _) => SetAgentEdge(!_sidebarLeft);
            rail.ContextMenu = new ContextMenu { Background = Theme.Card, Foreground = Theme.Ink, Items = { move } };
            rail.ContextMenu.Opened += (_, _) => move.Header = _sidebarLeft ? "Move to right edge" : "Move to left edge";
            if (_trial)
            {
                _agentWindow = NewTaskbar(rail);
                _agentWindow.Title = "Daybreak agent sidebar";
                _agentWindow.Width = rail.Width;
                _agentWindow.Height = Math.Max(1,Desktop.ActualHeight);
            }
            else
            {
                Grid.SetRow(rail,1);
                Home.Children.Add(rail);
            }
        }
        else RemoveAgentSidebar();
        LayoutAgentSidebar();
    }

    private void SetAgentEdge(bool left)
    {
        if (_closing || _sidebarLeft == left) return;
        _sidebarLeft = left;
        if (_agentRail == null) return;
        CloseStart();
        CloseTray();
        LayoutAgentSidebar();
    }

    private void LayoutAgentSidebar()
    {
        if (_agentRail is { } rail)
        {
            Desktop.Margin = new Thickness(_beforeRail.Left + LeftAgentInset, _beforeRail.Top,
                _beforeRail.Right + (_sidebarLeft ? 0 : rail.Width), _beforeRail.Bottom);
            if (!_trial) rail.HorizontalAlignment = _sidebarLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        }
        Home.UpdateLayout();
        if (_trial) RefreshDisplays();
        AvoidShellWidgets();
    }

    private void AgentCommand(string key)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (_closing || _agentRail == null || !IsEnabled) return;
            if (key == "agent-sidebar") ToggleAgentSidebar();
            else if (key == "choose") PickAgents(this);
            else if (key == "project-centre") OpenTool("projects");
            else if (key is "pulse" or "attention" or "briefing" or "activity") OpenTool(key);
            else if (key.StartsWith("agent:",StringComparison.Ordinal) && !_shellEvents.Private)
            {
                string id = key[6..];
                if (!_selection.Contains(id) || !ShellPulseSnapshot.Agents.Any(a => a.Id == id)) return;
                OpenTool("pulse");
                (Tool("pulse") as PulseDetails)?.RevealAgent(id);
            }
        },DispatcherPriority.Input);
    }

    private void RemoveAgentSidebar()
    {
        if (_agentRail is not { } rail) return;
        _agentRail = null;
        if (rail.ContextMenu != null) rail.ContextMenu.IsOpen = false;
        rail.InvokeCommand -= AgentCommand;
        Desktop.Margin = _beforeRail;
        if (_agentWindow == null) Home.Children.Remove(rail);
        else
        {
            bool previous = _retiringDisplays;
            _retiringDisplays = true;
            try { _agentWindow.Close(); }
            finally { _agentWindow = null; _retiringDisplays=previous; }
        }
    }

    internal void DisposeShellAgents()
    {
        _chatSession?.Forget();
        _shellConnections?.Dispose();
        _activityTimer?.Stop();
        _shellProviders = null;
        RemoveAgentSidebar();
    }
}
