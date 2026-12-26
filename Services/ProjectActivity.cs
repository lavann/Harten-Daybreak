using System;
using System.Collections.Generic;
using System.Linq;

namespace Daybreak;

internal sealed record ProjectAgents(int Linked, int Active, int Waiting, int Idle, int Attention, int Unavailable,
    IReadOnlyList<AgentEntry> Rows)
{
    internal IReadOnlySet<string> AttentionIds { get; init; } = new HashSet<string>();
}

internal sealed record ProjectApplication(string Name, int Saved, int Open, double? Cpu, long? WorkingSet,
    bool Shared, bool Uncertain)
{
    internal string AppKey { get; init; } = "";
}

internal static class ProjectActivity
{
    // Compare UUIDs canonically. Provider-defined slugs remain case sensitive.
    private static string Identity(string id) =>
        Guid.TryParseExact(id, "D", out var guid) ? guid.ToString("D") : id;

    // Use the full selected Pulse snapshot. A different workspace's view filter
    // must never expand or narrow the set linked to this project.
    internal static ProjectAgents Agents(Workspace workspace, PulseSnapshot pulse, AttentionSnapshot attention,
        bool privateDisplay) => Agents(workspace.AgentIds, pulse, attention, privateDisplay);

    internal static ProjectAgents Agents(IReadOnlyList<string> agentIds, PulseSnapshot pulse, AttentionSnapshot attention,
        bool privateDisplay)
    {
        var linked = agentIds.Where(AgentProviders.ValidId).Select(Identity).ToHashSet(StringComparer.Ordinal);
        var rows = pulse.Agents.Where(a => linked.Contains(Identity(a.Id)))
            .GroupBy(a => Identity(a.Id), StringComparer.Ordinal)
            .Select(group => group.MaxBy(a => a.Updated)!).ToArray();
        var needsAttention = attention.Items.Select(i => Identity(i.Agent.Id)).ToHashSet(StringComparer.Ordinal);
        // An active agent may have several pending questions and a separate
        // report. Count that agent once, independently of its running status.
        // When available, the inbox knows which questions were explicitly
        // acknowledged. Fall back to raw pending questions during startup.
        var ids = rows.Where(a => needsAttention.Contains(Identity(a.Id)) ||
            (attention.Checked == default && a.Questions.Count > 0) ||
            ((a.PendingInput || a.Status == "Waiting") && (!a.QuestionSignal || a.Questions.Count == 0)))
            .Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        return new(linked.Count, rows.Count(a => a.Status == "Active"), rows.Count(a => a.Status == "Waiting"),
            rows.Count(a => a.Status == "Idle"), ids.Count,
            linked.Count - rows.Length + rows.Count(a => a.Status is "Unknown" or "Stale"),
            privateDisplay ? [] : rows) { AttentionIds = privateDisplay ? new HashSet<string>() : ids };
    }

    internal static IReadOnlyList<LiveWindow> CaptureWindows() =>
        WorkspaceWindows.CaptureForSwitching(privacy: true)
            .Select(window => window with { ImagePath = null, AppUserModelId = null }).ToArray();

    // Each line reports only the processes owning matched windows. Never sum
    // processes by executable name or include a browser's renderer tree.
    internal static IReadOnlyList<ProjectApplication> Applications(Workspace workspace,
        IReadOnlyList<LiveWindow> live, IReadOnlyList<ProcessRow> processes)
    {
        var saved = workspace.Windows;
        if (saved.Length == 0) return [];
        var windows = live.Where(w => w.Handle != 0).DistinctBy(w => w.Handle).ToArray();
        var matches = WorkspaceLayout.Match(saved, windows.Select(w => w.Info).ToArray());
        var byApp = windows.ToLookup(w => w.Info.AppKey, StringComparer.Ordinal);
        var byPid = windows.ToLookup(w => w.ProcessId);
        var samples = processes.ToLookup(row => row.Id);
        var reported = new HashSet<uint>();
        // GroupBy retains first occurrence in the saved layout, including when
        // a profile is closed or window z-order changes between refreshes.
        var groups = Enumerable.Range(0, saved.Length).GroupBy(i => saved[i].AppKey, StringComparer.Ordinal)
            .Select(g => (Key: g.Key, Name: saved[g.First()].App, Slots: g.ToArray())).ToArray();
        var labels = groups.ToLookup(g => g.Name, StringComparer.OrdinalIgnoreCase);
        var numbers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ProjectApplication>(groups.Length);
        foreach (var group in groups)
        {
            string name = group.Name;
            if (labels[name].Count() > 1)
            {
                int number = numbers[name] = numbers.GetValueOrDefault(name) + 1;
                name += $" · {number}";
            }

            var matched = group.Slots.Where(i => matches[i] >= 0).Select(i => windows[matches[i]]).ToArray();
            bool uncertain = matched.Length < group.Slots.Length && byApp[group.Key].Count() > matched.Length;
            bool shared = false, alreadyReported = false;
            double? cpu = 0;
            long? memory = 0;
            foreach (var owner in matched.GroupBy(w => w.ProcessId))
            {
                uint pid = owner.Key;
                shared |= byPid[pid].Count() > owner.Count();
                alreadyReported |= reported.Contains(pid);
                // A process can exit between the window and counter samples.
                // Joining on a PID alone could show a different app's data.
                if (pid is 0 or > int.MaxValue || samples[(int)pid].Count() != 1 ||
                    samples[(int)pid].Single() is not { Started: > 0 } process ||
                    owner.Any(w => w.ProcessStarted != process.Started))
                {
                    uncertain = true;
                    continue;
                }
                shared |= process.Name.ToUpperInvariant() is "CHROME.EXE" or "MSEDGE.EXE" or "FIREFOX.EXE" or
                    "BRAVE.EXE" or "OPERA.EXE" or "VIVALDI.EXE" or "CHROMIUM.EXE";
                cpu = cpu.HasValue && process.Cpu is >= 0 and <= 100
                    ? Math.Min(100, cpu.Value + process.Cpu.Value) : null;
                memory = memory.HasValue && process.WorkingSet is long bytes && bytes >= 0 && bytes <= long.MaxValue - memory.Value
                    ? memory.Value + bytes : null;
            }
            // A shared host can span several browser profiles. Attribute its cost
            // to the first verified row only. Never display a partial sum as a total.
            if (matched.Length == 0 || uncertain || alreadyReported)
            {
                cpu = null;
                memory = null;
            }
            else reported.UnionWith(matched.Select(w => w.ProcessId));
            result.Add(new ProjectApplication(name, group.Slots.Length, matched.Length, cpu, memory, shared, uncertain)
                { AppKey = group.Key });
        }
        return result;
    }
}
