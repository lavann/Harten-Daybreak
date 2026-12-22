using System;
using System.Linq;

namespace Daybreak;

internal static class SidebarLayoutChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        string[] primary = ["osk", "controls", "project-centre", "system-tray", "codex", "explorer", "note", "reminders"];
        string[] secondary = ["settings", "pin", "network", "sound"];
        string[] icons = [.. primary, .. secondary];
        const int minimum = SidebarLayout.Minimum;
        const int many = 32;

        var typical = SidebarLayout.Fit(864, true, 2);
        expect(typical.ButtonHeight >= 40 && typical.AppRows == 2 && typical.Usage > minimum &&
            primary.All(typical.Shows), "864 DIPs fit both app groups, expanded meters and primary commands");
        expect(typical.More && typical.Shows("more") && !secondary.Any(typical.Shows),
            "864 DIPs keep secondary shortcuts behind More");
        var busy = SidebarLayout.Fit(864, true, many);
        expect(busy.AppRows >= 2 && busy.More, "a busy 864-DIP sidebar retains complete app rows and More");
        var tall = SidebarLayout.Fit(1080, true, many);
        expect(icons.All(tall.Shows) && tall.Usage > 0 && tall.Clock > 0 && !tall.More,
            "1080 DIPs expose every command without an overflow button");

        bool fits = true, targets = true, rows = true, shortcuts = true, stable = true, rounding = true;
        int[] counts = [0, 1, 2, 5, many];
        foreach (bool apps in new[] { false, true })
        for (int height = 320; height <= 1440; height++)
        {
            var empty = SidebarLayout.Fit(height, apps, 0);
            int previousRows = 0;
            foreach (int groups in counts)
            {
                var layout = SidebarLayout.Fit(height, apps, groups);
                int occupied = layout.Start + layout.Work + layout.Pulse + layout.Inbox + layout.Usage +
                    layout.Clock + 4 * layout.Gap + layout.ButtonHeight * layout.VisibleIcons +
                    (apps ? SidebarLayout.Picker : 0) + SidebarLayout.Row * layout.AppRows;
                fits &= layout.Gap >= 0 && occupied <= layout.Height && layout.Height <= height;
                targets &= layout.Start >= minimum && layout.Work >= minimum && layout.Pulse >= minimum &&
                    layout.Inbox >= minimum && layout.ButtonHeight >= minimum &&
                    (layout.Usage == 0 || layout.Usage >= minimum) && (layout.Clock == 0 || layout.Clock >= minimum);
                rows &= layout.AppRows >= previousRows && layout.AppRows <= (apps ? groups : 0);
                rows &= layout.AppRows >= SidebarLayout.Fit(height - 1, apps, groups).AppRows;
                previousRows = layout.AppRows;
                int shown = icons.Count(layout.Shows);
                shortcuts &= layout.Shows("osk") && layout.Shows("more") == layout.More &&
                    layout.More == (shown < icons.Length || layout.Usage == 0 || layout.Clock == 0) &&
                    layout.VisibleIcons == shown + (layout.More ? 1 : 0);
                stable &= apps ? icons.All(key => layout.Shows(key) == empty.Shows(key)) &&
                    layout.More == empty.More && layout.Usage == empty.Usage && layout.Clock == empty.Clock
                    : layout == empty;
                rounding &= layout == SidebarLayout.Fit(height + .875, apps, groups);
            }
        }
        expect(fits, "320–1440 DIPs fit all header cards, controls, four gaps, picker and complete app rows");
        expect(targets, "all visible command targets respect the minimum height");
        expect(rows, "whole app rows never disappear as height grows and never exceed the group count");
        expect(shortcuts, "visible icon accounting agrees with command availability and overflow");
        expect(stable, "opening or closing apps cannot reshuffle commands or affect a hidden app strip");
        expect(rounding, "fractional heights only spend the available whole DIPs");
    }
}
