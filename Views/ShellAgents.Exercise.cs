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
            OpenTool("pulse");
            ObserveShellAgents(updated);
            if (Tool("pulse") is not PulseDetails { IsVisible:true } pulse ||
                ShellAttentionCount!=2 || !_feed.Items.Any(n=>n.Action=="attention"))
                throw new InvalidOperationException("No live attention update.");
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
            if (ShellAttentionCount!=2 || ShellAttentionSnapshot.Items.Any(i=>i.Agent.Name!="" || i.Agent.Summary!="") ||
                _feed.Items.Any(n=>n.Action=="attention") || _shellProviders!=null)
                throw new InvalidOperationException("Private display did not clear agent details.");
        }
        finally
        {
            Tool("attention")?.Close();
            Tool("pulse")?.Close();
            if (AgentSidebarVisible) ToggleAgentSidebar();
            ConfigureShellAgents([],false);
            _feed.Quiet=quiet;
        }
        if (!_usable.SequenceEqual(original)) throw new InvalidOperationException("Sidebar left a work-area gap.");
    }
}
