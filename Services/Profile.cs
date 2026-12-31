using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Daybreak;

// The fractions are of the space left after subtracting the widget's size.
// Both screen edges therefore remain reachable when a display is resized.
internal sealed record WidgetPosition(double X, double Y, string? Display = null, int Layer = 0)
{
    // The two square tiles share a design row. Keep a horizontal adjustment
    // independent of that row's top when the desktop work area changes.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UseDefaultTop { get; init; }

    internal double RestoreTop(double original, double areaTop, double travel) =>
        UseDefaultTop && Display == null ? original : areaTop + Y * travel;

    internal WidgetPosition AlignTop(double dropped, double peerTop, WidgetPosition? peer)
    {
        // Only an explicit drop opts in. Unrelated custom placements and old
        // profiles are never inferred to be aligned just because they are close.
        if (Math.Abs(dropped - peerTop) > 5 ||
            !string.Equals(Display, peer?.Display, StringComparison.OrdinalIgnoreCase))
            return this with { UseDefaultTop = false };
        if (peer == null || (Display == null && peer.UseDefaultTop))
            return this with { UseDefaultTop = true };
        // Equal-height tiles on the same display have identical travel.
        return this with { Y = peer.Y, UseDefaultTop = false };
    }

    internal bool Valid => X is >= 0 and <= 1 && Y is >= 0 and <= 1 &&
        Display is not { Length: > 256 } && Layer is >= 0 and <= 100;

    internal static double Fraction(double offset, double travel) =>
        travel <= 0 ? 0 : Math.Clamp(offset / travel, 0, 1);
}

internal sealed record Profile
{
    public string Note { get; init; } = "";
    public DateTimeOffset? Edited { get; init; }
    public List<string> Tasks { get; init; } = [];
    public bool LightHeading { get; init; }
    public bool HideDock { get; init; }
    public bool CommandCentre { get; init; }
    public bool BarAutoHide { get; init; }
    public bool AutoHideWindowsTaskbar { get; init; }
    public bool BarRight { get; init; }
    public bool ShowRunningApps { get; init; } = true;
    public bool ShowTaskbar { get; init; }
    public bool DaybreakOnly { get; init; }
    public bool WindowsKeyStart { get; init; }
    public bool WindowsKeyFiles { get; init; }
    public bool TaskManagerOverride { get; init; }
    public bool AltTabSwitcher { get; init; }
    public bool TaskbarPreviews { get; init; } = true;
    public bool TaskbarJumpLists { get; init; } = true;
    public bool ShowCodexQuota { get; init; }
    public bool ExtraTaskbars { get; init; }
    public bool ShiftSnap { get; init; }
    public bool SnapSidesWithoutShift { get; init; }
    public bool QuietNotifications { get; init; }
    public bool WindowShortcut { get; init; } = true;
    public bool HideWindowTitles { get; init; }
    internal bool PrivateWindows => PulsePrivate || HideWindowTitles;
    public string ThemeName { get; init; } = "Daybreak";
    public string StartShortcut { get; init; } = "Ctrl+Alt+Space";
    public bool TaskManagerShortcut { get; init; }
    public bool Weather { get; init; }
    public string City { get; init; } = "London";
    public double Latitude { get; init; } = 51.507;
    public double Longitude { get; init; } = -0.128;
    public double Scale { get; init; } = 1;
    public string[] PulseThreads { get; init; } = [];
    public bool PulsePrivate { get; init; }
    public string AttentionWidget { get; init; } = "Always";
    internal bool ShowAgentTile(int count) => PulseThreads.Length != 0 &&
        (!CommandCentre || AttentionWidget == "Always" || (AttentionWidget == "WhenNeeded" && count > 0));
    public double PulseWidthFactor { get; init; } = 1;
    public double PulseHeightFactor { get; init; } = 1;
    internal PulseSize TileSize => new(PulseWidthFactor, PulseHeightFactor);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? PulseScale { get; init; } // v0.3 profile migration only.
    public double PulseWindowWidth { get; init; }
    public double PulseWindowHeight { get; init; }
    public Dictionary<string, WidgetPosition>? Positions { get; init; }
    public Dictionary<string, WidgetPosition>? CommandPositions { get; init; }

    // Start with Classic's positions, then keep each profile's layout independent.
    internal Dictionary<string, WidgetPosition>? ActivePositions =>
        CommandCentre ? CommandPositions ?? Positions : Positions;
    internal WidgetPosition? Position(string key) => ActivePositions?.GetValueOrDefault(key);
    internal Profile ClearPositions() => CommandCentre
        ? this with { CommandPositions = new() } : this with { Positions = null };
    internal Profile PrepareLayout()
    {
        var profile = NormalizeTaskbar();
        return CommandCentre && CommandPositions == null
            ? profile with { CommandPositions = Positions == null ? new() : new(Positions) } : profile;
    }

    // A missing replacement bar must never opt the next launch into hiding
    // Windows. Only the recovery guard manages auto-hide in Daybreak-only mode.
    private Profile NormalizeTaskbar()
    {
        if (!DaybreakOnly) return this;
        if (!CommandCentre || !ShowTaskbar) return this with { DaybreakOnly = false, AutoHideWindowsTaskbar = false };
        return AutoHideWindowsTaskbar ? this with { AutoHideWindowsTaskbar = false } : this;
    }

    internal Profile WithPosition(string key, WidgetPosition position)
    {
        var next = new Dictionary<string, WidgetPosition>();
        if (ActivePositions != null)
            foreach (var item in ActivePositions.OrderBy(pair => pair.Value.Layer))
                if (item.Key != key) next[item.Key] = item.Value with { Layer = next.Count + 1 };
        next[key] = position with { Layer = next.Count + 1 };
        return CommandCentre ? this with { CommandPositions = next } : this with { Positions = next };
    }
    internal const int NoteLimit = 4000, ItemLimit = 100, ItemLength = 180;

    internal static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Harten", "Daybreak");

    internal static Profile Load(string folder)
    {
        var path = Path.Combine(folder, "state.json");
        if (!File.Exists(path)) return new Profile();
        var state = JsonSerializer.Deserialize<Profile>(File.ReadAllText(path));
        if (state == null || state.Note == null || state.Note.Length > NoteLimit ||
            state.Tasks == null || state.Tasks.Count > ItemLimit || state.Tasks.Any(t => t == null || t.Length > ItemLength) ||
            state.PulseThreads == null || state.PulseThreads.Length > 100 ||
            state.PulseScale is < 0.75 or > 2 || !state.TileSize.Valid ||
            state.PulseWindowWidth is < 0 or > 65535 ||
            state.PulseWindowHeight is < 0 or > 65535 ||
            state.PulseThreads.Any(id => !AgentProviders.ValidId(id)) ||
            state.City == null || state.Scale is < .75 or > 1.25 || Math.Abs(state.Latitude) > 90 ||
            Math.Abs(state.Longitude) > 180) throw new InvalidDataException("Check the Daybreak settings file.");
        if (state.ThemeName is not ("Daybreak" or "Harten" or "Light" or "Dark"))
            state = state with { ThemeName = "Daybreak" };
        if (state.AttentionWidget is not ("WhenNeeded" or "Always" or "Off"))
            state = state with { AttentionWidget = "Always" };
        if (state.StartShortcut is not ("Ctrl+Alt+Space" or "Ctrl+Alt+D" or "Off"))
            state = state with { StartShortcut = "Off" };
        if (state.Positions is { } positions &&
            (positions.Count > 32 || positions.Values.Any(p => p == null || !p.Valid)))
            state = state with { Positions = null };
        if (state.CommandPositions is { } centre &&
            (centre.Count > 32 || centre.Values.Any(p => p == null || !p.Valid)))
            state = state with { CommandPositions = null };
        state = state.NormalizeTaskbar();
        return state.PulseScale is double old
            ? state with { PulseWidthFactor = old, PulseHeightFactor = old, PulseScale = null }
            : state;
    }

    internal void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        string temp = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(NormalizeTaskbar(), new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, Path.Combine(folder, "state.json"), true);
        }
        finally { File.Delete(temp); }
    }
}
