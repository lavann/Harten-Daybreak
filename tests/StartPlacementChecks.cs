using System;

namespace Daybreak;

internal static class StartPlacementChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        var normal = StartPlacement.Above(0, 0, 1481.6, 812, 8.8, 812);
        expect(normal == new StartPlacement(8.8, 88, 608, 716), "125% Start aligns to the bottom-left button beside a right sidebar");
        var lifted = StartPlacement.Above(0, 0, 1481.6, 812, 8.8, 780);
        expect(StartPlacement.Below(0, 52, 1920, 1080, 9, 52) == new StartPlacement(9, 60, 608, 716) &&
            StartPlacement.Below(-1280, -104, 0, 570, -1271, -92) == new StartPlacement(-1271, -84, 608, 646),
            "upper taskbar opens Start below the clicked button and respects expanded overlay bounds");
        expect(lifted == normal with { Top = 56 }, "raised Daybreak taskbar moves Start with it, without a second work-area deduction");
        expect(StartPlacement.Above(-1280, -104, 0, 570, -1271, 570) == new StartPlacement(-1271, -96, 608, 658),
            "short secondary display to the left and above primary");
        expect(StartPlacement.Above(54, 0, 1920, 1000, 63, 1000).Left == 63, "left sidebar already reserved");
        expect(StartPlacement.Above(100, 40, 500, 340, 470, 360) == new StartPlacement(108, 48, 384, 284),
            "Start fits a small work area including right-edge clamping");

        bool fits = true;
        foreach (double scale in new[] { 1d, 1.25, 1.5, 2.0 })
        foreach (double x in new[] { -1920d, 0, 1920 })
        for (int lift = 0; lift <= 96; lift++)
        {
            var rect = StartPlacement.Above(x / scale, -200 / scale, (x + 1380) / scale, 650 / scale,
                x / scale + 9, (650 - lift) / scale);
            fits &= Math.Abs(rect.Left * scale - x - 9 * scale) < .001 && rect.Top * scale >= -200 &&
                Math.Abs((rect.Top + rect.Height + 8) * scale - (650 - lift)) < .001;
        }
        expect(fits, "Start follows all reveal frames on mixed-scale displays with negative origins");
    }
}
