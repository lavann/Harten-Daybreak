using System;
using System.Linq;

namespace Daybreak;

internal sealed record WorkProfile(string Id, string Name, int MeterSeconds, int PulseSeconds,
    bool PauseWeather, WorkApp[] BackgroundApps)
{
    internal const int NameLimit = 60, AppLimit = 32, Limit = 64;

    // These IDs are persisted by linked workspaces. Give each new library its own editable list.
    internal static WorkProfile[] Defaults =>
    [
        new("f2404d0e-720c-4937-a266-5a75c00341c1", "Coding", 2, 5, false, []),
        new("605837c7-f6a2-4049-9140-3c0a8c115562", "Gaming", 10, 30, true, []),
        new("96c589cb-4ff1-4a8d-b6e0-67644b177192", "Deep work", 5, 10, true, [])
    ];

    internal static bool ValidId(string? id) =>
        id is { Length: 36 } && Guid.TryParseExact(id, "D", out var value) && value != Guid.Empty;

    internal bool Valid => ValidId(Id) && !string.IsNullOrWhiteSpace(Name) && Name.Length <= NameLimit &&
        !Name.Any(char.IsControl) && MeterSeconds is 2 or 5 or 10 && PulseSeconds is 5 or 10 or 15 or 30 &&
        BackgroundApps is { Length: <= AppLimit } && BackgroundApps.All(app => app is { Valid: true }) &&
        BackgroundApps.Select(app => app.ImageKey).Distinct(StringComparer.OrdinalIgnoreCase).Count() == BackgroundApps.Length;

    internal static bool IsDefaultList(WorkProfile[] profiles)
    {
        var defaults = Defaults;
        return profiles.Length == defaults.Length && profiles.Zip(defaults).All(pair =>
            pair.First.BackgroundApps.Length == 0 && pair.First.Id == pair.Second.Id &&
            pair.First.Name == pair.Second.Name && pair.First.MeterSeconds == pair.Second.MeterSeconds &&
            pair.First.PulseSeconds == pair.Second.PulseSeconds && pair.First.PauseWeather == pair.Second.PauseWeather);
    }
}
