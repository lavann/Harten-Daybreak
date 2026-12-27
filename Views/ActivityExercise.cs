using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Daybreak;

internal sealed partial class ShellHome
{
    // Synthetic observations only. No personal selection, editor process,
    // conversation files or persisted rules on the supervised test desktop.
    internal async Task ExerciseActivity()
    {
        if (!_trial || !ShellTrial.Hosted || _shellProviders != null || _shellEvents.SelectionCount != 0)
            throw new InvalidOperationException("Expected an isolated shell.");
        const string codex="00000000-0000-4000-8000-000000000001", claude="claude:latest", editor="vscode:all";
        var now = DateTimeOffset.UtcNow;
        var saved = ActivityRule.Create("vscode","Completed","bookmark");
        var notify = ActivityRule.Create("claude","Waiting",null);
        _shellEvents.Rules.Put(saved);
        _shellEvents.Rules.Put(notify);
        _shellEvents.Configure([codex,claude,editor],false);
        OpenTool("activity");
        var activity = Tool("activity") as ActivityWindow ?? throw new InvalidOperationException("Missing Activity.");
        try
        {
            var baseline = new PulseSnapshot([
                new(codex,"Design studio","Active","Preparing assets",now.AddSeconds(-9)),
                new(claude,"Claude Code","Active","Checking the project",now.AddSeconds(-7)),
                new(editor,"VS Code","Idle","Editor ready",now.AddSeconds(-6))],now.AddSeconds(-5),null);
            ActivityDelivery.Accept(_shellEvents,baseline,_feed,activity);
            var update = new PulseSnapshot([baseline.Agents[0],
                baseline.Agents[1] with { Status="Waiting", PendingInput=true, Updated=now.AddSeconds(-1) },
                baseline.Agents[2] with { Summary="Task complete", Updated=now.AddSeconds(-2), Completed=true }
            ],now,null) { Recent=[baseline.Agents[2] with { Status="Active", Updated=now.AddSeconds(-3), Summary="Task started" }] };
            ActivityDelivery.Accept(_shellEvents,update,_feed,activity);
            await Task.Delay(100);
            if (!activity.IsVisible || activity.Feed.Items.Count != 6 ||
                _shellEvents.Events.Count(e => e.Bookmarked) != 1 ||
                !_feed.Items.Any(n => n.Action=="activity" && n.Key.StartsWith("rule-",StringComparison.Ordinal)))
                throw new InvalidOperationException("Shell automation outcome was not visible.");
            activity.Query.Text = "VS Code";
            if (activity.Feed.Items.Count!=3) throw new InvalidOperationException("Activity search failed.");
            activity.Commands.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (activity.Feed.Items.Count<4) throw new InvalidOperationException("No local commands.");
            _shellEvents.Configure([claude],true);
            activity.Update(true);
            if (activity.Feed.Items.Count!=0 || activity.Rules.IsEnabled || _shellEvents.Events.Count!=0)
                throw new InvalidOperationException("Private display retained history.");
        }
        finally
        {
            activity.Close();
            _shellEvents.Rules.Remove(saved.Id);
            _shellEvents.Rules.Remove(notify.Id);
            _shellEvents.Configure([],false);
            _feed.ClearActivity();
        }
    }
}
