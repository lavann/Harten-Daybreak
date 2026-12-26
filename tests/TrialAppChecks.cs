using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class TrialAppChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        // All availability probes are synthetic. Never read or launch a system executable.
        string system = Path.GetFullPath(Path.Combine("Fixture", "System directory"));
        var notepad = new TrialApp("notepad", "Notepad", Path.Combine(system, "notepad.exe"));
        var charmap = new TrialApp("charmap", "Character Map", Path.Combine(system, "charmap.exe"));
        var winver = new TrialApp("winver", "About Windows", Path.Combine(system, "winver.exe"));
        var probes = new List<string>();
        bool Present(string path) { probes.Add(path); return true; }

        foreach (string relative in new[] { "", "System32", @"C:System32", @"\Windows\System32" })
            expect(TrialApp.Available(relative, true, Present).Count == 0 && probes.Count == 0,
                "an unqualified system directory is rejected before any file lookup");

        var client = TrialApp.Available(system, false, Present);
        expect(client.SequenceEqual([charmap, winver]) &&
            probes.SequenceEqual([charmap.Path, winver.Path]),
            "client trials never probe or offer redirected Notepad");
        probes.Clear();
        var server = TrialApp.Available(system, true, Present);
        expect(server.SequenceEqual([notepad, charmap, winver]) &&
            probes.SequenceEqual([notepad.Path, charmap.Path, winver.Path]),
            "server trial app keys and paths are restricted to the three system programs");
        expect(TrialApp.Available(system, true, path => path != notepad.Path).SequenceEqual(client),
            "a server without classic Notepad still offers the other tools");
        expect(TrialApp.Available(system, false, path => path == winver.Path).SequenceEqual([winver]) &&
            TrialApp.Available(system, true, _ => false).Count == 0,
            "missing applications are omitted without fallback commands");

        expect(TrialApp.Status(false, false, false, false) == TrialAppState.Starting &&
            TrialApp.Status(false, true, true, false) == TrialAppState.Starting,
            "a process without a visible surface is still starting");
        expect(TrialApp.Status(true, false, false, false) == TrialAppState.Open &&
            TrialApp.Status(true, false, true, false) == TrialAppState.Active,
            "focus distinguishes an open app from the active app");
        expect(TrialApp.Status(true, true, true, false) == TrialAppState.Minimised &&
            TrialApp.Status(true, true, false, false) == TrialAppState.Minimised,
            "minimising takes precedence over a lingering foreground report");
        expect(TrialApp.Status(true, false, true, true) == TrialAppState.Closing &&
            TrialApp.Status(true, true, false, true) == TrialAppState.Closing &&
            TrialApp.Status(false, false, false, true) == TrialAppState.Closing,
            "closing persists through focus loss, minimisation and disappearance");
    }
}
