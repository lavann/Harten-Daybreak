using System;
using System.IO;

namespace Daybreak;

internal static class WidgetAlignmentChecks
{
    internal static void Run(string folder, Action<bool, string> expect)
    {
        var ordinary = new WidgetPosition(.22, .61, Layer: 2);
        var aligned = ordinary.AlignTop(385, 380, null);
        expect(aligned.UseDefaultTop && aligned.X == ordinary.X && aligned.Y == ordinary.Y &&
            aligned.Layer == ordinary.Layer, "a drop at the five-DIP limit preserves the original fractions");
        foreach (var (top, travel, row) in new[] { (0d, 740d, 496.8), (-900d, 690d, -452d), (35d, 505d, 360d) })
        {
            expect(aligned.RestoreTop(row, top, travel) == row &&
                ordinary.RestoreTop(row, top, travel) == top + ordinary.Y * travel,
                "only an aligned tile follows its default row across work area and scale changes");
        }
        expect(aligned.AlignTop(291, 297, null) == ordinary, "a separate vertical drop releases the default row");
        expect(ordinary.AlignTop(294, 295, aligned) == aligned, "either tile can rejoin the default row");

        var custom = new WidgetPosition(.08, .4);
        var near = ordinary.AlignTop(301, 300, custom);
        expect(near == (ordinary with { Y = custom.Y }) &&
            near.RestoreTop(360, 20, 560) == custom.RestoreTop(360, 20, 560),
            "a custom row is shared by copying its vertical fraction without binding the two tiles");
        var other = custom with { Display = "Second" };
        expect(ordinary.AlignTop(300, 300, other) == ordinary && other.AlignTop(300, 300, null) == other,
            "an equal desktop Y on a different display does not snap");
        var both = (ordinary with { Display = "Second" }).AlignTop(298, 300, other);
        expect(both.Y == other.Y && !both.UseDefaultTop, "two secondary tiles can share a custom row");

        string isolated = Path.Combine(folder, "widget-alignment");
        try
        {
            var profile = new Profile
            {
                CommandCentre = true,
                Positions = new() { ["WeatherPanel"] = ordinary },
                CommandPositions = new() { ["WeatherPanel"] = aligned, ["MeterTile"] = custom }
            };
            profile.Save(isolated);
            var loaded = Profile.Load(isolated);
            expect(loaded.Position("WeatherPanel") == aligned && loaded.Position("MeterTile") == custom &&
                (loaded with { CommandCentre = false }).Position("WeatherPanel") == ordinary,
                "alignment survives restart and stays independent between profiles");
            var reset = loaded.ClearPositions();
            expect(reset.Position("WeatherPanel") == null && reset.Position("CalendarTile") == null &&
                (reset with { CommandCentre = false }).Position("WeatherPanel") == ordinary,
                "reset returns both tiles to the default row only in the selected profile");
        }
        finally
        {
            if (Directory.Exists(isolated))
            {
                File.Delete(Path.Combine(isolated, "state.json"));
                Directory.Delete(isolated);
            }
        }
    }
}
