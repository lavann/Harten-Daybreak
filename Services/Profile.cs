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
    public bool Weather { get; init; }
    public string City { get; init; } = "London";
    public double Latitude { get; init; } = 51.507;
    public double Longitude { get; init; } = -0.128;
    public double Scale { get; init; } = 1;
    public string[] PulseThreads { get; init; } = [];
    public bool PulsePrivate { get; init; }
    public double PulseWidthFactor { get; init; } = 1;
    public double PulseHeightFactor { get; init; } = 1;
    internal PulseSize TileSize => new(PulseWidthFactor, PulseHeightFactor);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? PulseScale { get; init; } // v0.3 profile migration only.
    public double PulseWindowWidth { get; init; }
    public double PulseWindowHeight { get; init; }
    public Dictionary<string, WidgetPosition>? Positions { get; init; }

    internal WidgetPosition? Position(string key) => Positions?.GetValueOrDefault(key);

    internal Profile WithPosition(string key, WidgetPosition position)
    {
        var next = new Dictionary<string, WidgetPosition>();
        if (Positions != null)
            foreach (var item in Positions.OrderBy(pair => pair.Value.Layer))
                if (item.Key != key) next[item.Key] = item.Value with { Layer = next.Count + 1 };
        next[key] = position with { Layer = next.Count + 1 };
        return this with { Positions = next };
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
            state.PulseThreads.Any(id => !Guid.TryParseExact(id, "D", out _)) ||
            state.City == null || state.Scale is < .75 or > 1.25 || Math.Abs(state.Latitude) > 90 ||
            Math.Abs(state.Longitude) > 180) throw new InvalidDataException("Check the Daybreak settings file.");
        if (state.Positions is { } positions &&
            (positions.Count > 32 || positions.Values.Any(p => p == null || !p.Valid)))
            state = state with { Positions = null };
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
            File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, Path.Combine(folder, "state.json"), true);
        }
        finally { File.Delete(temp); }
    }
}
