using System;
using System.Collections.Generic;
using System.Linq;

namespace Daybreak;

// Process samples and Pulse observations have no shared identity. Keep the
// resource totals separate from the count of selected local conversations.
internal sealed record CodexActivity(IReadOnlyList<ProcessRow> Processes, double? Cpu, long? WorkingSet,
    bool HasPulse, bool PrivateDisplay, int Active, int Waiting, int Idle, int Stale, int Errors, int Unknown)
{
    internal int Total => Active + Waiting + Idle + Stale + Errors + Unknown;

    // Exact executable basenames only. A name is a display hint, never proof
    // of ownership or a reason to include subprocesses such as a shell.
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "codex", "codex-command-runner", "codex-windows-sandbox-setup",
        "Codex Helper", "Codex Helper (Renderer)", "Codex Helper (GPU)", "Codex Helper (Plugin)"
    };

    private static bool Recognised(ProcessRow row)
    {
        if (row.Id <= 0 || string.IsNullOrEmpty(row.Name)) return false;
        var name = row.Name;
        return Names.Contains(name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name);
    }

    internal static CodexActivity Build(ProcessSnapshot snapshot, PulseSnapshot? pulse, bool privateDisplay)
    {
        var processes = snapshot.Processes.Where(Recognised).DistinctBy(row => row.Id).ToArray();
        double? cpu = processes.Length == 0 ? null : 0;
        long? memory = processes.Length == 0 ? null : 0;
        foreach (var row in processes)
        {
            // Like ProcessList, leave an incomplete total unknown. Missing CPU
            // on the first sample doesn't prevent reporting the working set.
            if (row.Cpu is double usage && double.IsFinite(usage) && usage is >= 0 and <= 100) cpu += usage;
            else cpu = null;
            if (row.WorkingSet is long bytes && bytes >= 0 && memory <= long.MaxValue - bytes) memory += bytes;
            else memory = null;
        }

        int active = 0, waiting = 0, idle = 0, stale = 0, errors = 0, unknown = 0;
        if (pulse != null)
        {
            // CanOpen accepts only a bare canonical Codex GUID. In both display
            // modes retain counts only, never thread IDs, titles or excerpts.
            foreach (var agent in pulse.Agents.Where(a => a.CanOpen).OrderByDescending(a => a.Updated)
                         .DistinctBy(a => a.Id, StringComparer.OrdinalIgnoreCase))
            {
                switch (agent.Status)
                {
                    case "Active": active++; break;
                    case "Waiting": waiting++; break;
                    case "Idle": idle++; break;
                    case "Stale": stale++; break;
                    case "Error": errors++; break;
                    default: unknown++; break;
                }
            }
        }
        bool hasPulse = pulse is { Error: null } && pulse.Checked != DateTimeOffset.MinValue;
        return new(processes, cpu, memory, hasPulse, privateDisplay, active, waiting, idle, stale, errors, unknown);
    }
}
