using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Daybreak;

internal sealed partial class ShellHome
{
    // The hosted trial exercises only synthetic observations. In particular,
    // opening these windows must not start a poll or touch a real profile.
    internal async Task ExerciseAgentsAsync()
    {
        if (!_trial || !ShellTrial.Hosted || _shellProviders != null || _selection.Length != 0 || AgentSidebarVisible)
            throw new InvalidOperationException("Expected an empty hosted shell.");
        const string id = "00000000-0000-4000-8000-000000000102";
        const string second = "local:sample-studio";
        var now = DateTimeOffset.UtcNow;
        var baseline = new PulseSnapshot([
            new(id,"Studio brief","Active","Preparing files",now.AddSeconds(-6)),
            new(second,"Studio check","Active","Checking files",now.AddSeconds(-6))],now.AddSeconds(-4),null);
        var updated = new PulseSnapshot([
            baseline.Agents[0] with { Updated=now,Questions=[new("paper",now.AddSeconds(-2),"Which size?",true)] },
            baseline.Agents[1] with { Updated=now.AddSeconds(-1),Status="Idle",Completed=true,Summary="Checks passed" }],now,null);
        var original = _usable.ToArray();
        static IEnumerable<Button> Buttons(DependencyObject root)
        {
            for (int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var child=VisualTreeHelper.GetChild(root,i);
                if (child is Button button) yield return button;
                foreach (var nested in Buttons(child)) yield return nested;
            }
        }
        static void Click(DependencyObject root,string label)
        {
            var button=Buttons(root).Single(b=>b.IsVisible && Equals(b.Content,label));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        bool quiet = _feed.Quiet;
        _feed.Quiet = true;
        try
        {
            ConfigureShellAgents([id,second],false);
            ObserveShellAgents(baseline);
            ToggleAgentSidebar();
            if (!AgentSidebarVisible || _agentWindow?.IsVisible != true ||
                _usable.Single(s=>s.Primary).Area.Width >= original.Single(s=>s.Primary).Area.Width)
                throw new InvalidOperationException("Sidebar did not reserve space.");
            var full = original.Single(s => s.Primary).Area;
            var right = _usable.Single(s => s.Primary).Area;
            var move = _agentRail!.ContextMenu!.Items.OfType<MenuItem>().Single();
            move.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var left = _usable.Single(s => s.Primary).Area;
            if (right.Left != full.Left || left.Right != full.Right || left.Width != right.Width ||
                _agentRail?.PulseButton.IsVisible != true || Desktop.Margin.Left <= _beforeRail.Left)
                throw new InvalidOperationException("Moving the agent sidebar left lost space or controls.");
            move.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (_usable.Single(s => s.Primary).Area != right || Desktop.Margin.Left != _beforeRail.Left)
                throw new InvalidOperationException("The right sidebar did not return to its original position.");
            OpenTool("pulse");
            ObserveShellAgents(updated);
            if (Tool("pulse") is not PulseDetails { IsVisible:true } pulse ||
                ShellAttentionCount!=2 || !_feed.Items.Any(n=>n.Action=="attention"))
                throw new InvalidOperationException("No live attention update.");
            pulse.UpdateLayout();
            var threads = Buttons(pulse).Where(b=>b.Tag is AgentEntry).ToArray();
            var export = threads.Single(b=>b.Tag is AgentEntry { Id:id }).ContextMenu;
            if (export == null || !export.Items.OfType<MenuItem>().Select(i=>i.Header as string)
                .SequenceEqual(new[]{"Export as HTML…","Export as Markdown…"}) ||
                threads.Single(b=>b.Tag is AgentEntry { Id:second }).ContextMenu != null)
                throw new InvalidOperationException("Expected exports only on the local Codex row.");
            OpenTool("briefing");
            if (Tool("briefing") is not BriefingWindow { IsVisible:true } brief ||
                brief.Report is not { Changed:2, Finished:1, Decisions:1, Reviews:1, Active:1 } ||
                !brief.Mark.IsEnabled || _briefingSummary!=brief.Report.Glance)
                throw new InvalidOperationException("The desktop and briefing disagree.");
            brief.UpdateLayout();
            Click(brief,"Mark caught up");
            if (brief.Report.Changed!=0 || brief.Report.Pending.Length!=2 || ShellAttentionCount!=2 ||
                brief.Mark.IsEnabled || _briefingSummary!="No new updates")
                throw new InvalidOperationException("A checkpoint changed pending work.");
            Click(brief,"Reset");
            if (brief.Report.Changed!=2) throw new InvalidOperationException("Briefing reset failed.");
            brief.UpdateLayout();
            Click(brief,"View question");
            if (Tool("attention") is not AttentionDetails { IsVisible:true } question)
                throw new InvalidOperationException("Could not follow a decision.");
            question.Close();
            pulse.UpdateLayout();
            Click(pulse,"My Attention");
            await Task.Delay(80);
            if (Tool("attention") is not AttentionDetails { IsVisible:true } inbox)
                throw new InvalidOperationException("My Attention did not open.");
            inbox.UpdateLayout();
            if (Buttons(inbox).Any(b=>b.Content as string is "Answer" or "Open in Codex ↗") ||
                !Buttons(inbox).Any(b=>Equals(b.Content,"Draft reply…")))
                throw new InvalidOperationException("Unexpected conversation action.");
            Click(inbox,"Mark reviewed");
            if (ShellAttentionCount!=1) throw new InvalidOperationException("Review failed.");
            Click(inbox,"Undo review");
            Click(inbox,"Already answered");
            if (ShellAttentionCount!=1 || ShellAttentionSnapshot.Decisions!=0)
                throw new InvalidOperationException("Question was not acknowledged.");
            Click(inbox,"Restore question");
            if (ShellAttentionCount!=2) throw new InvalidOperationException("Question was not restored.");
            inbox.Close();
            pulse.Close();
            ConfigureShellAgents([id,second],true);
            var redacted = updated.Agents.Select(a=>a with
            {
                Name="", Summary="", Questions=a.Questions.Select(q=>q with { Text="" }).ToArray()
            }).ToArray();
            ObserveShellAgents(new(redacted,now.AddSeconds(1),null));
            if (!brief.Report.Private || brief.Feed.Items.Count!=0 || brief.Mark.IsEnabled ||
                brief.Report.Decisions!=1 || _briefingSummary!="Private")
                throw new InvalidOperationException("Private briefing leaked a source or lost a decision.");
            if (ShellAttentionCount!=2 || ShellAttentionSnapshot.Items.Any(i=>i.Agent.Name!="" || i.Agent.Summary!="") ||
                _feed.Items.Any(n=>n.Action=="attention") || _shellProviders!=null)
                throw new InvalidOperationException("Private display did not clear agent details.");
        }
        finally
        {
            Tool("attention")?.Close();
            Tool("briefing")?.Close();
            Tool("pulse")?.Close();
            if (AgentSidebarVisible) ToggleAgentSidebar();
            ConfigureShellAgents([],false);
            _feed.Quiet=quiet;
        }
        if (!_usable.SequenceEqual(original)) throw new InvalidOperationException("Sidebar left a work-area gap.");
    }
}
