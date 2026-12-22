using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Daybreak;

internal enum ProcessSort { Name, Pid, Cpu, Memory, Gpu, Threads, Priority }

internal sealed record ProcessLine(string Name, int? Id, double? Cpu, long? WorkingSet,
    int? Threads, long? Started, int Count = 1, bool Nested = false, bool Expanded = false, double? Gpu = null,
    bool IsBackground = false, uint? Priority = null)
{
    public string Pid => Id?.ToString(CultureInfo.InvariantCulture) ?? "";
    internal static string Percent(double? value) => value switch { null => "—", > 0 and < .1 => "<0.1%", _ => $"{value:F1}%" };
    public string CpuLabel => Percent(Cpu);
    public string GpuLabel => Percent(Gpu);
    public string MemoryLabel => WorkingSet == null ? "—" : $"{WorkingSet.Value / 1048576d:N1}";
    public string ThreadLabel => IsBackground ? PriorityName : Threads?.ToString("N0") ?? "—";
    public string Label => Count > 1 ? $"{Name}  ({Count})" : Name;
    public string Glyph => Count == 1 ? "" : Expanded ? "\uE70D" : "\uE76C";
    public bool Indented => Nested;
    public bool Group => Count > 1;
    internal string PriorityName => Priority switch
    {
        0x20 => "Normal", 0x4000 => "Below normal", 0x40 => "Idle", 0x8000 => "Above normal",
        0x80 => "High", 0x100 => "Real time", _ => Group ? "Mixed" : "—"
    };
    internal int? PriorityOrder => Priority switch
    {
        0x40 => 0, 0x4000 => 1, 0x20 => 2, 0x8000 => 3, 0x80 => 4, 0x100 => 5, _ => null
    };
}

internal static class ProcessList
{
    // Group by executable name only. A group is not a process tree or a security identity.
    internal static ProcessLine[] Build(IReadOnlyList<ProcessRow> rows, string query,
        ProcessSort sort, bool descending, HashSet<string> expanded, bool group)
    {
        query = query.Trim();
        var filtered = rows.Where(p => query.Length == 0 ||
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Id.ToString(CultureInfo.InvariantCulture) == query)
            .Select(p => new ProcessLine(p.Name, p.Id, p.Cpu, p.WorkingSet, p.Threads, p.Started, Gpu: p.Gpu,
                IsBackground: p.IsBackground, Priority: p.Priority));
        if (!group) return Order(filtered).ToArray();

        var heads = new List<ProcessLine>();
        var children = new Dictionary<string, List<ProcessLine>>(StringComparer.OrdinalIgnoreCase);
        foreach (var set in filtered.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            var items = set.ToList();
            if (items.Count == 1) { heads.Add(items[0]); continue; }
            // An unknown counter must not quietly contribute zero to a total.
            var open = expanded.Contains(set.Key);
            heads.Add(new(set.Key, null,
                items.All(p => p.Cpu.HasValue) ? items.Sum(p => p.Cpu) : null,
                items.All(p => p.WorkingSet.HasValue) ? items.Sum(p => p.WorkingSet) : null,
                items.All(p => p.Threads.HasValue) ? items.Sum(p => p.Threads) : null,
                null, items.Count, Expanded: open,
                // GPU engine percentages from parallel workloads cannot simply be added.
                Gpu: items.Max(p => p.Gpu), IsBackground: items.All(p => p.IsBackground),
                Priority: items.All(p => p.Priority == items[0].Priority) ? items[0].Priority : null));
            if (open) children.Add(set.Key, items);
        }
        var result = new List<ProcessLine>(heads.Count);
        foreach (var head in Order(heads))
        {
            result.Add(head);
            if (head.Expanded)
                foreach (var item in Order(children[head.Name])) result.Add(item with { Nested = true });
        }
        return result.ToArray();

        IOrderedEnumerable<ProcessLine> Order(IEnumerable<ProcessLine> source)
        {
            var names = StringComparer.OrdinalIgnoreCase;
            double? Key(ProcessLine row) => sort switch
            {
                ProcessSort.Cpu => row.Cpu, ProcessSort.Memory => row.WorkingSet,
                ProcessSort.Pid => row.Id, ProcessSort.Threads => row.Threads, ProcessSort.Gpu => row.Gpu,
                ProcessSort.Priority => row.PriorityOrder, _ => null
            };
            if (sort == ProcessSort.Name)
                return (descending ? source.OrderByDescending(p => p.Name, names) :
                    source.OrderBy(p => p.Name, names)).ThenBy(p => p.Id);
            var known = source.OrderBy(p => Key(p) == null);
            return (descending ? known.ThenByDescending(Key) : known.ThenBy(Key))
                .ThenBy(p => p.Name, names).ThenBy(p => p.Id);
        }
    }
}
