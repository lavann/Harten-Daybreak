using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Daybreak;

// All colours belong to the app. Applying a palette never edits Windows settings.
internal static class Theme
{
    private static readonly string[] Keys =
    [
        "Ink", "Muted", "Accent", "AccentInk", "Surface", "Card", "Soft", "Line", "Hover",
        "Positive", "Warning", "Danger", "Bar", "BarAlt", "BarInk", "BarMuted",
        "BarAccent", "BarWarm", "BarCool", "Dock"
    ];

    private static readonly Dictionary<string, Dictionary<string, Brush>> Palettes = new()
    {
        ["Daybreak"] = Palette(
            "0D202D 506975 056D79 FFFFFF F4F8FA FFFFFF E1ECEF C9D8E1 DAF2F3 " +
            "007258 8A4600 A42B41 102A37 081822 F1FAFD ABBFCC 5BE6CC FFCA71 8FCFFF DB1D303D",
            "EAF4F8FC", "D2D1E1EA"),
        ["Harten"] = Palette(
            "F3F7F4 BAC8C2 F0B44D 17130B 101614 1A2723 253630 34453F 30453F " +
            "8BD4BD FFD98A FFA59A 1A2723 101614 F3F7F4 BAC8C2 F0B44D FFD98A 94D5C7 F51A2723",
            "FA1A2723", "F4101614"),
        ["Light"] = Palette(
            "17201D 53615C 1D6256 FFFFFF F4F6F2 FFFFFF E9EEE9 D2DAD4 D8EAE5 " +
            "166556 884400 B12438 FFFFFF E9EEE9 17201D 44544C 006455 8E4900 245693 F9FFFFFF",
            "FDFFFFFF", "F9F4F6F2"),
        ["Dark"] = Palette(
            "F0F5FF B4C1D1 92C9FF 0C2035 10151C 1D2530 283442 3F5062 304A63 " +
            "78E5C0 FFC682 FFA2AE 1A2230 10151C F1F6FF B4C5D7 96CCFF FFD59E 9AC8FF F51A2230",
            "FC1F2936", "F6131A24")
    };

    private static Dictionary<string, Brush> Palette(string tokens, string top, string bottom)
    {
        static Color Read(string value) => (Color)ColorConverter.ConvertFromString("#" + value);
        string[] colors = tokens.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (colors.Length != Keys.Length) throw new InvalidOperationException("Incomplete palette.");
        var result = new Dictionary<string, Brush>();
        for (int i = 0; i < Keys.Length; i++)
        {
            var brush = new SolidColorBrush(Read(colors[i]));
            brush.Freeze();
            result.Add(Keys[i], brush);
        }
        var glass = new LinearGradientBrush(Read(top), Read(bottom), new Point(0,0), new Point(.3,1));
        glass.Freeze();
        result["Glass"] = glass;
        return result;
    }

    internal static string Name { get; private set; } = "Daybreak";
    internal static bool IsDaybreak => Name == "Daybreak";
    internal static bool IsHarten => Name == "Harten";
    internal static bool IsDark => Name is "Dark" or "Harten";
    internal static Brush Swatch(string name, string key) => Palettes[name][key];
    internal static void Apply(string name)
    {
        Name = Palettes.ContainsKey(name) ? name : "Daybreak";
        var resources = Application.Current.Resources;
        foreach (var pair in Palettes[Name]) resources["Db" + pair.Key] = pair.Value;
        resources["Glass"] = Glass;
        resources["Ink"] = Ink;
        NativeTaskbar.ChangedAll();
    }

    internal static Brush Ink => Swatch(Name, "Ink");
    internal static Brush Muted => Swatch(Name, "Muted");
    internal static Brush Accent => Swatch(Name, "Accent");
    internal static Brush AccentInk => Swatch(Name, "AccentInk");
    internal static Brush Surface => Swatch(Name, "Surface");
    internal static Brush Card => Swatch(Name, "Card");
    internal static Brush Soft => Swatch(Name, "Soft");
    internal static Brush Line => Swatch(Name, "Line");
    internal static Brush Hover => Swatch(Name, "Hover");
    internal static Brush Positive => Swatch(Name, "Positive");
    internal static Brush Warning => Swatch(Name, "Warning");
    internal static Brush Danger => Swatch(Name, "Danger");
    internal static Brush Bar => Swatch(Name, "Bar");
    internal static Brush BarAlt => Swatch(Name, "BarAlt");
    internal static Brush BarInk => Swatch(Name, "BarInk");
    internal static Brush BarMuted => Swatch(Name, "BarMuted");
    internal static Brush BarAccent => Swatch(Name, "BarAccent");
    internal static Brush BarWarm => Swatch(Name, "BarWarm");
    internal static Brush BarCool => Swatch(Name, "BarCool");
    internal static Brush Glass => Swatch(Name, "Glass");
    internal static Brush Dock => Swatch(Name, "Dock");
}
