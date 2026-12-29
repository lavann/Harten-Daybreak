using System;
using System.Collections.Generic;
using System.Linq;

namespace Daybreak;

internal sealed record SwitchGroup(string Key, string Name, IReadOnlyList<LiveWindow> Windows, bool Active)
{
    // Per-snapshot display numbers survive a neighbour closing. They never
    // serve as activation keys and don't require keeping any previous titles.
    internal int Number { get; init; }
    internal IReadOnlyList<int> WindowNumbers { get; init; } = [];

    // The poll can lag a focus change. Group buttons always open the chooser.
    internal bool ShouldMinimise(nint foreground) =>
        foreground != 0 && Windows.Count == 1 && Windows[0].Handle == foreground;
}

internal static class SwitchList
{
    // Record equality alone compares the snapshot lists by reference.
    // Include process creation time, display, privacy labels and window order.
    internal static bool Same(IReadOnlyList<SwitchGroup> first, IReadOnlyList<SwitchGroup> second)
    {
        if (first.Count != second.Count) return false;
        for (int i = 0; i < first.Count; i++)
        {
            var a = first[i];
            var b = second[i];
            if (a.Key != b.Key || a.Name != b.Name || a.Active != b.Active || a.Number != b.Number ||
                !a.WindowNumbers.SequenceEqual(b.WindowNumbers) || !a.Windows.SequenceEqual(b.Windows)) return false;
        }
        return true;
    }

    internal static int MoveSelection(int count, int selected, int delta)
    {
        if (count <= 0) return -1;
        if (selected < 0) return delta switch { > 0 => 0, < 0 => count - 1, _ => -1 };
        return (int)Math.Clamp((long)selected + delta, 0, count - 1);
    }

    internal static IReadOnlyList<SwitchGroup> Build(IReadOnlyList<LiveWindow> captured, nint foreground,
        bool privacy, IReadOnlyList<SwitchGroup>? previous = null)
    {
        var old = new Dictionary<string, (int Rank, SwitchGroup Group)>(StringComparer.Ordinal);
        if (previous != null)
            for (int i = 0; i < previous.Count; i++) old.TryAdd(previous[i].Key, (i, previous[i]));

        var handles = new HashSet<nint>();
        var sessions = new HashSet<string>(StringComparer.Ordinal);
        var windows = new List<LiveWindow>(captured.Count);
        foreach (var w in captured)
        {
            if (w.Handle <= 0 || w.ProcessId == 0 || w.ProcessId == Environment.ProcessId ||
                string.IsNullOrWhiteSpace(w.Info.AppKey) || string.IsNullOrWhiteSpace(w.Info.SessionKey) ||
                handles.Contains(w.Handle) || sessions.Contains(w.Info.SessionKey)) continue;
            handles.Add(w.Handle);
            sessions.Add(w.Info.SessionKey);
            windows.Add(w);
        }

        // GroupBy preserves capture order. Stable sorting keeps surviving
        // groups in place and appends new ones in their initial z-order.
        var groups = windows.GroupBy(w => w.Info.AppKey, StringComparer.Ordinal)
            .OrderBy(g => old.TryGetValue(g.Key, out var prior) ? prior.Rank : int.MaxValue)
            .Select(g => (g.Key, Name: AppName(g.First().Info.App), Rows: g)).ToArray();
        var names = groups.ToLookup(g => g.Name, StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<SwitchGroup>(groups.Length);
        foreach (var group in groups)
        {
            var prior = old.GetValueOrDefault(group.Key).Group;
            int number = prior?.Number ?? 0;
            if (number == 0 && names[group.Name].Count() > 1) number = 1;
            string name = number == 0 ? group.Name : $"{group.Name} · {number}";
            while (!used.Add(name)) name = $"{group.Name} · {++number}";

            var (rows, ordinals) = DisplayRows(group.Rows, prior, name, privacy);
            result.Add(new SwitchGroup(group.Key, name, rows, rows.Any(w => w.Handle == foreground))
            {
                Number = number, WindowNumbers = ordinals
            });
        }
        return result;
    }

    private static (LiveWindow[] Rows, int[] Numbers) DisplayRows(IEnumerable<LiveWindow> source,
        SwitchGroup? previous, string app, bool privacy)
    {
        // A recycled handle with a new session is a new window. A document
        // rename or a change of foreground doesn't change a window's rank.
        static (nint, uint, string) Identity(LiveWindow w) => (w.Handle, w.ProcessId, w.Info.SessionKey);
        var ranks = new Dictionary<(nint, uint, string), int>();
        if (previous != null)
            for (int i = 0; i < previous.Windows.Count; i++) ranks.TryAdd(Identity(previous.Windows[i]), i);
        var rows = source.OrderBy(w => ranks.GetValueOrDefault(Identity(w), int.MaxValue)).ToArray();
        var numbers = new int[rows.Length];
        var taken = new HashSet<int>();
        int next = 1;
        var labels = new string[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            if (previous != null && ranks.TryGetValue(Identity(rows[i]), out int index))
                numbers[i] = index < previous.WindowNumbers.Count ? previous.WindowNumbers[index] : index + 1;
            if (numbers[i] <= 0 || !taken.Add(numbers[i]))
            {
                while (!taken.Add(next)) next++;
                numbers[i] = next++;
            }
            string title = privacy ? "" : Clean(rows[i].Title);
            labels[i] = title.Length == 0 ? $"Window {numbers[i]}" : title;
        }

        var duplicates = labels.ToLookup(title => title, StringComparer.OrdinalIgnoreCase);
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            string title = labels[i];
            if (duplicates[title].Count() > 1) title = $"{numbers[i]} · {title}";
            while (!unique.Add(title)) title = $"{numbers[i]} · {title}";
            rows[i] = row with
            {
                Title = title,
                Info = row.Info with { App = app, CaptionKey = privacy ? "" : row.Info.CaptionKey }
            };
        }
        return (rows, numbers);
    }

    private static string Clean(string? text) => string.IsNullOrWhiteSpace(text)
        ? "" : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string AppName(string label)
    {
        string name = Clean(label);
        return name.Length == 0 || name.Contains('\\') || name.Contains('/') ? "Application" : name;
    }

    internal static IReadOnlyList<LiveWindow> Filter(IReadOnlyList<SwitchGroup> groups, string? groupKey, string query)
    {
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return groups.Where(g => groupKey == null || g.Key == groupKey)
            .SelectMany(g => g.Windows.Where(w => words.All(word =>
                g.Name.Contains(word, StringComparison.OrdinalIgnoreCase) ||
                w.Title.Contains(word, StringComparison.OrdinalIgnoreCase))))
            .ToArray();
    }
}
