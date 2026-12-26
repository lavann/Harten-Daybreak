using System;
using System.Collections.Generic;
using System.Linq;

namespace Daybreak;

// A cycle is a snapshot. Refreshes must never move the user's selection
// under them, or change its identity if a window closes while Alt is down.
internal sealed record CycleTarget(nint Handle, string App, string Title, LiveWindow? External);

internal static class AltTabOrder
{
    internal static CycleTarget[] Build(IReadOnlyList<SwitchGroup> groups, IEnumerable<CycleTarget> local,
        IEnumerable<nint> order, nint foreground, bool privacy)
    {
        var byHandle = new Dictionary<nint, CycleTarget>();
        foreach (var group in groups)
            for (int i = 0; i < group.Windows.Count; i++)
            {
                var window = group.Windows[i];
                int number = group.WindowNumbers.Count > i ? group.WindowNumbers[i] : i + 1;
                if (privacy) window = window with
                {
                    Title = $"Window {number}", Info = window.Info with { CaptionKey = "" }
                };
                byHandle.TryAdd(window.Handle, new(window.Handle, group.Name, window.Title, window));
            }
        int own = 0;
        foreach (var item in local)
            byHandle.TryAdd(item.Handle, privacy ? item with { Title = $"Window {++own}" } : item);
        // EnumWindows gives a fresh stacking order independent of taskbar
        // pin order. Promote the foreground window past always-on-top tools.
        var list = new List<CycleTarget>();
        foreach (nint handle in order)
            if (handle != 0 && byHandle.Remove(handle, out var target))
            {
                if (handle == foreground) list.Insert(0, target);
                else list.Add(target);
            }
        return list.ToArray();
    }

    internal static int Next(int count, int index, bool reverse)
    {
        if (count < 1) return -1;
        if (index < 0 || index >= count) return reverse ? count - 1 : 0;
        return (index + (reverse ? count - 1 : 1)) % count;
    }
}
