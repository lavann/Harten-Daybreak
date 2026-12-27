using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace Daybreak;

public partial class App
{
    private readonly BriefingHistory _briefingHistory = new(Profile.Folder);
    private BriefingWindow? _briefing;

    // Like My Attention, the queue spans all selected sources even when
    // a workspace has narrowed the live Pulse list.
    private DailyBriefing ReadBriefing(BriefingRange range) =>
        DailyBriefing.Build(_allAgents,_attention,_profile.PulseThreads,_profile.PulsePrivate,_briefingHistory,range);

    private void RefreshBriefing()
    {
        _briefing?.Update();
        _board.AgentTile.UpdateBriefing(DailyBriefing.GlanceFor(_allAgents,_attention,_profile.PulseThreads,
            _profile.PulsePrivate,_briefingHistory));
    }

    private string? ResumeContext()
    {
        if (_profile.PulsePrivate || _profile.PrivateWindows) return null;
        var parts=new List<string>();
        if (_activity.Name is { } workspace) parts.Add(workspace);
        if (_work.Active?.Name is { } profile) parts.Add(profile);
        if (_sessionLibrary?.Book.Latest is { } session)
        {
            int windows=session.Apps?.Count??0, tabs=session.Tabs?.Tabs.Length??0;
            string total=windows==1 ? "1 window" : $"{windows} windows";
            if (tabs!=0) total+=tabs==1 ? " and 1 Files tab" : $" and {tabs} Files tabs";
            parts.Add($"Last session · {total}");
        }
        return string.Join("   /   ",parts);
    }

    private void ShowBriefing()
    {
        if (_briefing==null)
        {
            BriefingWindow? window=null;
            void Open(string command)
            {
                if (_terminating || window!=_briefing || window?.IsVisible!=true) return;
                if (command=="choose") ChooseBriefingSources(window);
                else Dispatch(command);
            }
            window=new BriefingWindow(false,_briefingHistory,ReadBriefing,ResumeContext,Open,
                NavigateBriefing,RefreshActivity,RefreshBriefing);
            _briefing=window;
            window.Closed+=(_,_)=> { if (_briefing==window) _briefing=null; };
            window.Show();
        }
        if (_briefing?.WindowState==WindowState.Minimized) _briefing.WindowState=WindowState.Normal;
        _briefing?.Activate();
        RefreshActivity();
    }

    private async void ChooseBriefingSources(Window owner)
    {
        try { await ChooseActivitySources(owner); }
        catch(Exception ex) when (FilesWindow.Expected(ex))
        {
            if (owner.IsVisible) MessageBox.Show(owner,"Couldn’t load local sources. Try Agent Pulse.","Daily briefing");
        }
    }

    private bool NavigateBriefing(BriefingRow row,bool request)
    {
        if (_terminating || _dialogOpen || _profile.PulsePrivate || _briefing?.IsVisible!=true ||
            !_profile.PulseThreads.Contains(row.Id) || !_allAgents.Agents.Any(a=>a.Id==row.Id)) return false;
        if (request)
        {
            if (row.Request==null || !_attention.Items.Contains(row.Request)) return false;
            Dispatch("attention");
            return _attentionDetails?.RevealBriefingItem(row.Request)==true;
        }
        if (row.Codex) return CodexLink.Open(row.Id);
        Dispatch("activity");
        return _activityWindow?.RevealSource(row.Id)==true;
    }
}

internal sealed partial class ShellHome
{
    // No desktop profile or conversation launch in any shell mode.
    private readonly BriefingHistory _shellBriefing = new(null);

    private DailyBriefing ReadShellBriefing(BriefingRange range) => DailyBriefing.Build(
        ShellPulseSnapshot,ShellAttentionSnapshot,_selection,ShellAgentProfile.PulsePrivate,_shellBriefing,range);

    private void RefreshShellBriefing()
    {
        if (_closing) return;
        UpdateBriefingCard(DailyBriefing.GlanceFor(ShellPulseSnapshot,ShellAttentionSnapshot,_selection,
            ShellAgentProfile.PulsePrivate,_shellBriefing));
        (Tool("briefing") as BriefingWindow)?.Update();
    }

    private Window CreateBriefingWindow()
    {
        string Context() => string.Join("   /   ",new[]{ShellProjectName,ShellProfileName,"Session-only history"}
            .Where(s=>!string.IsNullOrWhiteSpace(s)));
        void Open(string key)
        {
            if (_closing || Tool("briefing") is not { IsVisible:true } view) return;
            if (key=="choose") PickAgents(view);
            else OpenTool(key=="project-centre" ? "projects" : key);
        }
        bool Navigate(BriefingRow row,bool request)
        {
            if (_closing || _shellEvents.Private || Tool("briefing")?.IsVisible!=true || !_selection.Contains(row.Id) ||
                !ShellPulseSnapshot.Agents.Any(a=>a.Id==row.Id)) return false;
            if (request)
            {
                if (row.Request==null || !ShellAttentionSnapshot.Items.Contains(row.Request)) return false;
                OpenTool("attention");
                return (Tool("attention") as AttentionDetails)?.RevealBriefingItem(row.Request)==true;
            }
            OpenTool("pulse");
            if (Tool("pulse") is not PulseDetails pulse) return false;
            pulse.RevealAgent(row.Id);
            return true;
        }
        return new BriefingWindow(true,_shellBriefing,ReadShellBriefing,Context,Open,Navigate,
            ReadShellActivity,RefreshShellBriefing);
    }
}
