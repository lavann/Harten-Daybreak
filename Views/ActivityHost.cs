using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Daybreak;

internal static class ActivityDelivery
{
    internal static void Accept(ActivityTimeline timeline, PulseSnapshot snapshot, DaybreakNotifications feed,
        ActivityWindow? window)
    {
        var matches = timeline.Observe(snapshot);
        // A burst produces a single alert. The timeline keeps the individual
        // suggestions. A notification can only take the user to Activity.
        if (matches.Count != 0)
        {
            var one = matches[0];
            feed.Post("rule-" + one.RuleId + "-" + one.At.UtcTicks,
                matches.Count == 1 ? one.Title : $"{matches.Count} automation matches",
                matches.Count == 1 ? one.Message : "Review the updates in Agent Activity.", "activity");
        }
        window?.Update();
    }
}

public partial class App
{
    private ActivityTimeline _timeline = null!;
    private ActivityWindow? _activityWindow;

    private void StartActivity()
    {
        _timeline = new ActivityTimeline(Profile.Folder);
        _timeline.Configure(_profile.PulseThreads,_profile.PulsePrivate);
    }

    private void ShowActivity(bool rules)
    {
        if (_activityWindow == null)
        {
            var view = new ActivityWindow(_timeline,false,ChooseActivitySources,Dispatch,RefreshActivity)
                { ConnectionStatus=()=>_connections?.Status };
            _activityWindow = view;
            view.Closed += (_,_) => { if (_activityWindow == view) _activityWindow = null; };
            view.Show();
        }
        _activityWindow?.BringForward();
        if (rules) Dispatcher.InvokeAsync(() => _activityWindow?.EditRules());
    }

    private async Task ChooseActivitySources(Window owner)
    {
        if (_dialogOpen || _terminating) return;
        _dialogOpen = true;
        try
        {
            var next = await Settings.SelectPulse(owner,_profile,sources:true);
            if (next == null || _terminating || !owner.IsVisible) return;
            if (Commit(_profile with { PulseThreads=next.PulseThreads, PulsePrivate=next.PulsePrivate }))
            {
                if (Desktop) ShowDesktop();
                RefreshActivity();
            }
        }
        finally { _dialogOpen = false; }
    }

    private void RefreshActivity()
    {
        _nextPulse = DateTimeOffset.MinValue;
        RefreshAgents();
    }
}

internal sealed partial class ShellHome
{
    // A fresh shell starts with no providers, no rules and no file polling.
    // The ordinary Daybreak profile, answer journal and workspace stay separate.
    private readonly ActivityTimeline _shellEvents = new(null);
    private AgentProviders? _shellProviders;
    private DispatcherTimer? _activityTimer;
    private string[] _selection = [];
    private bool _samplingActivity;

    private ActivityWindow ActivityTool() => new(_shellEvents,true,ChooseShellSources,
        command => OpenTool(command switch
        {
            "performance" => "monitor", "daybreak-files" => "files", _ => command
        }), ReadShellActivity) { ConnectionStatus=()=>_shellConnections?.Status };

    private Task ChooseShellSources(Window owner) => SelectShellSources(owner, true);

    private async Task SelectShellSources(Window owner, bool sources)
    {
        if (_choosingAgents || _closing) return;
        _choosingAgents = true;
        try
        {
            await SelectShellSourcesCore(owner,sources);
        }
        finally { _choosingAgents = false; }
    }

    private async Task SelectShellSourcesCore(Window owner, bool sources)
    {
        var choices = await Task.Run(new AgentProviders(shell:true).Choices);
        if (_closing || !owner.IsVisible) return;
        var picker = new PulseSetup(owner,choices,_selection,_shellEvents.Private,sources:sources,shell:true);
        if (picker.ShowDialog()!=true || _closing) return;
        _=ShellConnections;
        ConfigureShellAgents(picker.Selected.ToArray(),picker.Privacy);
        _shellProviders = _selection.Length == 0 ? null : new AgentProviders(shell:true);
        _activityTimer ??= new(TimeSpan.FromSeconds(ShellPulseSeconds), DispatcherPriority.Background,
            (_,_) => ReadShellActivity(), Dispatcher);
        _activityTimer.IsEnabled = _shellProviders != null;
        ReadShellActivity();
    }

    private bool _shellEventPending;

    private void OnShellSignal()
    {
        if (_closing || _shellEvents.Private) return;
        if (_samplingActivity) _shellEventPending=true;
        else ReadShellActivity();
    }

    private async void ReadShellActivity()
    {
        if (_closing || _shellProviders is not { } source || _selection.Length==0) return;
        if (_samplingActivity) return;
        _samplingActivity = true;
        var ids = _selection;
        bool privacy = _shellEvents.Private;
        try
        {
            var snapshot = await Task.Run(()=>
            {
                _shellConnections?.Prepare(source);
                return source.Read(ids,privacy,DateTimeOffset.UtcNow);
            });
            if (_closing || source != _shellProviders) return;
            ObserveShellAgents(snapshot);
        }
        finally
        {
            _samplingActivity = false;
            if (!_closing && (_shellEventPending || source != _shellProviders) && _shellProviders != null)
            {
                _shellEventPending=false;
                ReadShellActivity();
            }
        }
    }
}
