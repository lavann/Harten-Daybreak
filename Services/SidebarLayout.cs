using System;

namespace Daybreak;

// All distances are WPF device-independent pixels. Keep the set of shortcuts
// stable as apps open and close. Only their spacing and the app viewport flex.
internal readonly record struct SidebarLayout(
    int Height, int Start, int Work, int Pulse, int Inbox, int Usage, int Clock, int Gap,
    int ButtonHeight, int AppRows, int Shortcuts)
{
    internal const int Minimum = 40, Picker = 44, Row = 44;
    private const int Compact = 5 * Minimum + 52 + 4 * 4 + 4; // five buttons, Pulse, four gaps, rounding
    private static readonly string[] Priority =
    [
        "date", "controls", "system-tray", "tasks", "project-centre", "note", "reminders",
        "explorer", "codex", "settings", "pin", "network", "sound"
    ];

    internal bool More => Shortcuts < Priority.Length;
    internal int VisibleIcons => 1 + (More ? 1 : 0) + Shortcuts - (Clock > 0 ? 1 : 0) - (Usage > 0 ? 1 : 0);

    internal bool Shows(string command) => command switch
    {
        "osk" => true,
        "more" => More,
        _ => Array.IndexOf(Priority, command, 0, Shortcuts) >= 0
    };

    internal static SidebarLayout Fit(double height, bool apps, int groups)
    {
        int required = Compact + (apps ? Picker : 0);
        int available = (int)Math.Clamp(Math.Floor(double.IsFinite(height) ? height : required), required, 100000);
        int free = available - required;
        int shortcuts = 0, slots = 0;
        int start = Minimum, work = Minimum, pulse = 52, gap = 4, usage = 0, clock = 0;

        // Reserve one complete app row before adding optional commands. Pause
        // expansion at each milestone until the entire next item fits.
        bool Take(int cost)
        {
            if (free < cost) return false;
            free -= cost;
            return true;
        }

        if (!apps || Take(Row))
        {
            if (apps) slots++;
            while (shortcuts < Priority.Length)
            {
                string next = Priority[shortcuts];
                if (apps && next is "project-centre" or "settings")
                {
                    if (!Take(Row)) break;
                    slots++;
                }
                if (next == "project-centre")
                {
                    // Grow in steps no larger than one app row. Gaining a few
                    // pixels must never make an app disappear from the list.
                    if (!Take(44)) break;
                    usage = 84;
                    if (!Take(14 + 12 + 6 + 2 + 2 + 4 * 2)) break;
                    start = 54; work = 52; pulse = 58; usage = 86; clock = 42; gap = 6;
                }
                // The last pair of shortcuts replaces More, so it costs one slot.
                if (!Take(Minimum)) break;
                switch (next)
                {
                    case "date": clock = Minimum; break;
                    case "tasks": usage = Minimum; break;
                }
                shortcuts++;
                if (shortcuts == Priority.Length - 1) shortcuts++;
            }
        }

        int rows = apps ? Math.Min(Math.Max(0, groups), slots + free / Row) : 0;
        free += (slots - rows) * Row;
        var layout = new SidebarLayout(available, start, work, pulse, Minimum, usage, clock, gap,
            Minimum, rows, shortcuts);
        return layout with { ButtonHeight = Minimum + Math.Min(8, free / layout.VisibleIcons) };
    }
}
