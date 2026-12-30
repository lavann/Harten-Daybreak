using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

// The shell trial never loads the normal desktop profile or writes its settings.
internal sealed record DesktopPicture(string Display, string Workspace, string Source)
{
    internal static bool BuiltIn(string path) => path is "Sunrise" or "Dusk" or "Forest" or "Ocean";
    internal static bool LocalImage(string? path) =>
        path is { Length: > 3 and <= 1024 } && char.IsAsciiLetter(path[0]) &&
        path[1] == ':' && path[2] == '\\' && !path.AsSpan(2).Contains(':') &&
        !path.Any(char.IsControl) && path.Split('\\').All(part => part is not ("." or "..")) &&
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";
    internal bool Valid => Display is { Length: > 0 and <= 128 } && Workspace != null &&
        (Workspace == "" || Guid.TryParseExact(Workspace, "D", out _)) && (BuiltIn(Source) || LocalImage(Source));
}

internal sealed record DesktopPreferences
{
    internal static DesktopPreferences Current { get; set; } = new();
    internal static DesktopPreferences Shell { get; set; } = new() { Enabled = true };
    internal const string Primary = "main";
    internal const string FileName = "desktop.json";
    public bool Enabled { get; init; }
    public bool Icons { get; init; } = true;
    public bool BarTop { get; init; }
    public string BarSize { get; init; } = "Standard";
    public bool BarAutoHide { get; init; }
    public bool DirectTaskbar { get; init; } = true;
    public DesktopPicture[] Pictures { get; init; } = [];
    public string[] Hidden { get; init; } = [];
    public Dictionary<string, string> Shortcuts { get; init; } = new();
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,WidgetPosition>? ShellTiles { get; init; }
    internal static readonly string[] Widgets = ["Heading","CalendarTile","WeatherPanel","MeterTile","NoteTile","ReminderTile","Clock","ShellAttention"];
    internal static readonly string[] Actions = ["daybreak-files","personalise","gallery","note","search","calc","monitor","attention","project-centre","controls","activity","sessions"];
    // Reserve D, P, T, W for the existing global shortcuts. Function keys
    // and all Windows-key combinations are deliberately outside this list.
    internal const string Letters = "ABCEFGHIJKLMNOQRSUVXYZ0123456789";
    internal string Picture(string device, string? workspace) =>
        Pictures.FirstOrDefault(p => p.Display == device && p.Workspace == (workspace ?? ""))?.Source ??
        Pictures.FirstOrDefault(p => p.Display == device && p.Workspace == "")?.Source ?? "Sunrise";

    internal DesktopPreferences WithPicture(string device, string workspace, string? source)
    {
        var keep = Pictures.Where(p => p.Display != device || p.Workspace != workspace);
        return this with { Pictures = source == null ? keep.ToArray() : [..keep, new(device, workspace, source)] };
    }

    internal bool Valid => BarSize is "Compact" or "Standard" or "Large" &&
        Hidden != null && Hidden.Length <= Widgets.Length && Hidden.All(Widgets.Contains) &&
        (ShellTiles==null || ShellTiles.Count<=Widgets.Length && ShellTiles.All(p=>Widgets.Contains(p.Key) &&
            p.Value is {Valid:true,Display:null})) &&
        Pictures is { Length: <= 256 } && Pictures.All(p => p is { Valid: true }) &&
        Pictures.DistinctBy(p => (p.Display,p.Workspace)).Count() == Pictures.Length &&
        Shortcuts != null && Shortcuts.Count <= Actions.Length &&
        Shortcuts.All(k => Actions.Contains(k.Key) && k.Value is { Length: 1 } && Letters.Contains(k.Value[0])) &&
        Shortcuts.Values.Distinct().Count() == Shortcuts.Count;

    internal static DesktopPreferences Load(string folder)
    {
        string path = Path.Combine(folder, FileName);
        if (!File.Exists(path)) return new();
        if (new FileInfo(path).Length > 2_000_000) throw new InvalidDataException();
        var state = JsonSerializer.Deserialize<DesktopPreferences>(File.ReadAllBytes(path));
        return state is { Valid: true } ? state : throw new InvalidDataException();
    }

    internal void Save(string folder)
    {
        if (!Valid) throw new InvalidDataException("Check the picture list and shortcut keys.");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, FileName);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
