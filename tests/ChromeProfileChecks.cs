using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Daybreak;

internal static class ChromeProfileChecks
{
    // Independent fixtures for Windows Chrome, Chrome.UserData.Profile17 and Profile59.
    private const string Default = "F92601DE864AE008CA5B3E35C8CDC2E983FC2DC9082728896B10AA511215AEC5";
    private const string First = "12EA583DC38D73A84E13DAFF0C8180C87E559D11B2C4E2C5669EA1A0BC9507CE";
    private const string Second = "C178E064A1E48E70317F7DEBACCBB31877FC8C2C99ADF6C4EE857648676CF1E8";
    private const string PerUser = "9EFB60CF9FE97534A2B6E6B0AF2B7235331D5B784CC293034E5D9946955FB687";

    internal static void Run(string folder, Action<bool,string> expect)
    {
        var root = Path.Combine(folder, "User Data");
        var profiles = new[] { "Default", "Profile 17", "Profile 59", "Profile 017", "Profile 170", "Guest Profile" };
        var bounds = new WorkspaceBounds(0,0,500,400);
        WorkspaceWindow Saved(string key) => new(key, "Google Chrome", "session", "", "Display", bounds, bounds, "Maximized");
        try
        {
            foreach (var name in profiles)
            {
                Directory.CreateDirectory(Path.Combine(root, name));
                if (name != "Profile 170") File.WriteAllText(Path.Combine(root, name, "Preferences"), "opaque");
            }
            var index = ChromeProfiles.Index(root, "Chrome");
            expect(index.Count == 3, "exclude guest, malformed and incomplete Chrome folders");
            expect(index.GetValueOrDefault(First) == "Profile 17", "match older saved profile with no catalogue id");
            expect(index.GetValueOrDefault(Second) == "Profile 59", "second profile matches independently");
            expect(index.GetValueOrDefault(Default) == "Default", "Chrome default profile identity");
            expect(ChromeProfiles.Index(root, "Chrome.ABCDEFGHIJKLMNOPQRSTUVWXYZ").GetValueOrDefault(PerUser) == "Profile 17",
                "use a registered per-user Chrome base ID");
            expect(ChromeProfiles.Index(root, "ChromeBeta").Count == 0, "do not infer other channels");
            var both = new[] { Saved(First), Saved(Second) };
            expect(ChromeProfiles.Missing(both, []).Count == 2, "two saved profiles require two launches");
            expect(ChromeProfiles.Missing(both, [Saved(First) with { State = "Minimized" }]).Single().AppKey == Second,
                "minimised first profile only suppresses its own launch");
            expect(ChromeProfiles.Missing(both, both).Count == 0, "do not duplicate open profiles");
            expect(ChromeProfiles.Missing([Saved(First),Saved(First)], []).Count == 1, "once per profile");
            var info = ChromeProfiles.StartInfo("chrome.exe", "Profile 17");
            expect(!info.UseShellExecute && info.ArgumentList.SequenceEqual(new[] {
                "--profile-directory=Profile 17","--new-window","about:blank" }), "one profile argument and a blank page only");
            foreach (var unsafeName in new[] { "", "Guest Profile", "Profile -4", "Profile 017", "Profile 1\\x",
                         "Profile 1 --anything", "Profile 1\n", "..", "Profile 1/../../", "Profile 1\"" })
                expect(!ChromeProfiles.ValidFolder(unsafeName), "only canonical profile directory names");
            File.Delete(Path.Combine(root,"Profile 17","Preferences"));
            expect(!ChromeProfiles.Index(root,"Chrome").ContainsKey(First), "removed profile cannot fall back to Default");
        }
        finally
        {
            foreach (var name in profiles)
            {
                File.Delete(Path.Combine(root,name,"Preferences"));
                Directory.Delete(Path.Combine(root,name));
            }
            Directory.Delete(root);
        }
    }
}
