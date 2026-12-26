using System;
using System.Collections.Generic;
using System.IO;

namespace Daybreak;

internal enum TrialAppState { Closed, Starting, Open, Active, Minimised, Closing }

internal sealed record TrialApp(string Key, string Name, string Path)
{
    // A fixed set of native programs. On Windows clients the Notepad stub can
    // hand off to a packaged app on another desktop. Only offer it on Server.
    internal static IReadOnlyList<TrialApp> Available(string system, bool server, Func<string, bool> exists)
    {
        if (!System.IO.Path.IsPathFullyQualified(system)) return [];
        var apps = new List<TrialApp>();
        void Add(string key, string name)
        {
            string file = System.IO.Path.Combine(system, key + ".exe");
            if (exists(file)) apps.Add(new(key, name, file));
        }
        if (server) Add("notepad", "Notepad");
        Add("charmap", "Character Map");
        Add("winver", "About Windows");
        return apps.AsReadOnly();
    }

    internal static TrialAppState Status(bool visible, bool minimised, bool foreground, bool closing) =>
        closing ? TrialAppState.Closing : !visible ? TrialAppState.Starting :
        minimised ? TrialAppState.Minimised : foreground ? TrialAppState.Active : TrialAppState.Open;
}
