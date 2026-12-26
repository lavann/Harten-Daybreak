using System;
using System.Collections.Generic;
using System.Linq;

namespace Daybreak;

internal static class WorkspaceLayout
{
    // Both normal restore rectangles and work areas are in absolute screen pixels.
    // State (including minimized and maximized) is applied separately by the host.
    internal static WorkspaceBounds Map(WorkspaceWindow saved, IReadOnlyList<WorkspaceScreen> screens)
    {
        if (saved.Area.Width <= 0 || saved.Area.Height <= 0 || saved.Bounds.Width <= 0 || saved.Bounds.Height <= 0)
            throw new ArgumentException("The saved window or its work area has no size.", nameof(saved));

        var usable = screens.Where(s => s.Area.Width > 0 && s.Area.Height > 0 &&
            (long)s.Area.Left + s.Area.Width <= int.MaxValue && (long)s.Area.Top + s.Area.Height <= int.MaxValue);
        var screen = usable.FirstOrDefault(s => !string.IsNullOrWhiteSpace(saved.Device) &&
                         string.Equals(s.Device, saved.Device, StringComparison.OrdinalIgnoreCase))
                     ?? usable.FirstOrDefault(s => s.Primary) ?? usable.FirstOrDefault()
                     ?? throw new InvalidOperationException("No usable display work area is available.");
        var from = saved.Area;
        var to = screen.Area;
        var window = saved.Bounds;
        var x = MapAxis(window.Left, window.Width, from.Left, from.Width, to.Left, to.Width);
        var y = MapAxis(window.Top, window.Height, from.Top, from.Height, to.Top, to.Height);
        return new WorkspaceBounds(x.Start, y.Start, x.Size, y.Size);
    }

    internal static (int Start, int Size) MapAxis(int start, int size, int oldOrigin, int oldSize,
        int newOrigin, int newSize)
    {
        // Move an overhanging window back inside before scaling. Only shrink a
        // window for clipping when it is larger than the whole work area.
        size = Math.Min(size, oldSize);
        long offset = Math.Clamp((long)start - oldOrigin, 0L, oldSize - size);
        // Round shared edges identically so two snapped windows keep their seam.
        int Edge(long value) => (int)((value * newSize + oldSize / 2) / oldSize);
        int left = Math.Min(Edge(offset), newSize - 1);
        int right = Math.Max(Edge(offset + size), left + 1);
        return (newOrigin + left, right - left);
    }

    internal static int[] Match(IReadOnlyList<WorkspaceWindow> saved, IReadOnlyList<WorkspaceWindow> current)
    {
        var result = Enumerable.Repeat(-1, saved.Count).ToArray();
        var taken = new bool[current.Count];
        var available = Enumerable.Range(0, current.Count).ToLookup(i => current[i].AppKey, StringComparer.Ordinal);
        foreach (var group in Enumerable.Range(0, saved.Count).GroupBy(i => saved[i].AppKey, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(group.Key)) continue;
            int[] slots = group.ToArray();
            int[] candidates = available[group.Key].ToArray();
            if (candidates.Length == 0) continue;

            // Permit a title change for an unambiguous single-window app.
            // A leftover editor window in a multi-window app could be unrelated.
            if (slots.Length == 1 && candidates.Length == 1)
            {
                result[slots[0]] = candidates[0];
                continue;
            }
            MatchBy(window => window.SessionKey);
            MatchBy(window => window.CaptionKey);

            void MatchBy(Func<WorkspaceWindow, string> key)
            {
                var wanted = Unique(slots.Where(i => result[i] < 0), i => key(saved[i]));
                var found = Unique(candidates.Where(i => !taken[i]), i => key(current[i]));
                foreach (var (identity, slot) in wanted)
                {
                    if (slot < 0 || !found.TryGetValue(identity, out int index) || index < 0) continue;
                    result[slot] = index;
                    taken[index] = true;
                }
            }
        }
        return result;
    }

    private static Dictionary<string, int> Unique(IEnumerable<int> indices, Func<int, string> key)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var index in indices)
        {
            var identity = key(index);
            if (string.IsNullOrWhiteSpace(identity)) continue;
            if (!result.TryAdd(identity, index)) result[identity] = -1;
        }
        return result;
    }
}
