using System;
using System.ComponentModel;
using System.IO;
using Surface = Daybreak.OnScreenKeyboard.Surface;

namespace Daybreak;

internal static class OnScreenKeyboardChecks
{
    // Synthetic window observations only. Never call Show or IsVisible here.
    internal static void Run(Action<bool, string> expect)
    {
        var visible = new Surface(12, 345, true, false);
        var minimized = visible with { Minimized = true };
        var hidden = visible with { Visible = false };
        expect(visible.Showing && !minimized.Showing && !hidden.Showing && !default(Surface).Showing,
            "a minimized keyboard may keep WS_VISIBLE without being on screen");
        expect(!(visible with { Handle = 0 }).Showing && !(visible with { Pid = 0 }).Showing,
            "unverified handles cannot light the keyboard indicator");

        var info = OnScreenKeyboard.StartInfo();
        string expected = Path.Combine(Environment.SystemDirectory, "osk.exe");
        expect(Path.IsPathFullyQualified(info.FileName) && info.FileName == expected &&
            info.WorkingDirectory == Environment.SystemDirectory && info.UseShellExecute && info.Verb == "open" &&
            info.Arguments.Length == 0 && info.ArgumentList.Count == 0, "fixed system keyboard only, without arguments or elevation");
        expect(OnScreenKeyboard.SystemImage(expected.ToUpperInvariant()), "system keyboard identity is case insensitive");
        foreach (var image in new[] { null, "osk.exe", @"C:\Example\osk.exe", expected + ".other", expected + " /option" })
            expect(!OnScreenKeyboard.SystemImage(image), "do not trust a name, another location, or a command line");

        int restores = 0, launches = 0;
        bool Exercise(Surface?[] readings, bool restoreAccepted = true, bool launchAccepted = true)
        {
            int index = 0;
            restores = launches = 0;
            return OnScreenKeyboard.ShowCore(() => readings[Math.Min(index++, readings.Length - 1)], handle =>
            {
                if (handle != visible.Handle) throw new Exception("Unexpected keyboard target");
                restores++;
                return restoreAccepted;
            }, () => { launches++; return launchAccepted; });
        }

        expect(Exercise([visible]) && restores == 0 && launches == 0, "leave an open keyboard alone");
        expect(Exercise([default(Surface)]) && restores == 0 && launches == 1, "request one launch if absent");
        expect(Exercise([minimized]) && restores == 1 && launches == 0, "restore the verified minimized keyboard");
        expect(Exercise([hidden]) && restores == 1 && launches == 0, "reveal the verified hidden keyboard");
        expect(Exercise([minimized, visible]) && restores == 0 && launches == 0, "respect an intervening manual restore");
        expect(Exercise([minimized], false) && restores == 1 && launches == 1, "fallback once if Windows declines restore");
        expect(Exercise([minimized, minimized, visible], false) && restores == 1 && launches == 0,
            "no fallback when the keyboard has already returned");
        expect(!Exercise([minimized], false, false) && restores == 1 && launches == 1, "surface a denied fallback");
        foreach (Surface? stale in new Surface?[] { null, default(Surface), minimized with { Pid = 346 }, minimized with { Handle = 13 } })
            expect(!Exercise([minimized, stale]) && restores == 0 && launches == 0,
                "never send a request after the original window disappears or changes ownership");
        expect(!Exercise([null]) && restores == 0 && launches == 0, "a failed check is distinct from absence");
        expect(!OnScreenKeyboard.ShowCore(() => default(Surface), _ => true, () => throw new Win32Exception(5)),
            "access failure returns false without escalating or retrying");
    }
}
