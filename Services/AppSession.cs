using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Daybreak;

// These rows are projections for the review dialog. Selecting an app also
// selects all its windows so a single remaining window cannot be mistaken for
// another document of the same app. Browser profiles have separate keys.
internal sealed record AppSessionItem(string Key, string Name, string Detail, int Count, bool CanReopen, bool AutoEligible);

internal sealed record AppSession(WorkspaceWindow[] Windows, TaskbarPin[] Launchers)
{
    internal const int Limit = 256;
    internal static AppSession Empty { get; } = new([], []);
    internal int Count => Windows.Length;

    internal static bool Digest(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);

    private static bool Label(string value) => !value.Any(c => char.IsControl(c) ||
        char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) &&
        value.IndexOfAny(['\\','/']) < 0;

    internal static bool Supported(WorkspaceWindow row) => row.Valid && Digest(row.AppKey) &&
        Digest(row.SessionKey) && (row.CaptionKey == "" || Digest(row.CaptionKey)) &&
        Label(row.App) && Label(row.Device.Replace("\\", "")) && !string.IsNullOrWhiteSpace(row.Device);

    // Validate a closed launch vocabulary. No arbitrary shortcut, arguments,
    // script, URI or unqualified program name is interpreted from a session.
    internal static bool Ordinary(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path).ToUpperInvariant();
        return name.Length > 0 && Label(path.Replace("\\","")) &&
            !path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) &&
            name is not ("HARTEN.DAYBREAK" or "DAYBREAK" or "CHROME" or "EXPLORER" or "TASKMGR" or
                "APPLICATIONFRAMEHOST" or "RUNTIMEBROKER" or "SHELLEXPERIENCEHOST" or "STARTMENUEXPERIENCEHOST" or
                "CMD" or "POWERSHELL" or "PWSH" or "POWERSHELL_ISE" or "WSCRIPT" or "CSCRIPT" or
                "RUNDLL32" or "REGSVR32" or "MSHTA" or "MSIEXEC" or "CONHOST" or "DLLHOST");
    }

    internal static string ImageKey(string path) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("exe:" + path.ToUpperInvariant())));

    internal bool Valid
    {
        get
        {
            if (Windows is not { Length: <= Limit } || Launchers is not { Length: <= Limit } ||
                Windows.Any(w => w == null || !Supported(w)) ||
                Windows.DistinctBy(w => w.SessionKey).Count() != Windows.Length ||
                Launchers.Any(p => p is not { Valid: true }) ||
                Launchers.DistinctBy(p => p.Key).Count() != Launchers.Length) return false;
            var windows = Windows.ToLookup(w => w.AppKey, StringComparer.Ordinal);
            foreach (var pin in Launchers)
            {
                if (!windows.Contains(pin.Key) || windows[pin.Key].Any(w => w.App != pin.Name ||
                    w.CatalogId != pin.CatalogId) || pin.ChromeProfile != (pin.Name == ChromeProfiles.Browser)) return false;
                if (pin.Executable is string path && (!Ordinary(path) || ImageKey(path) != pin.Key)) return false;
            }
            return true;
        }
    }

    internal AppSessionItem[] Items => Windows.GroupBy(w => w.AppKey).Select(group =>
    {
        int count = group.Count();
        string label = $"{count} {(count == 1 ? "window" : "windows")}";
        var pin = Launchers.FirstOrDefault(p => p.Key == group.Key);
        string kind = pin switch
        {
            null => "Layout only · open the app yourself",
            { ChromeProfile:true } => "Chrome profile " + group.Key[..6] + " · blank window",
            { Executable: string path } => "Manual restore · " + path,
            _ => "Registered app"
        };
        return new AppSessionItem(group.Key, group.First().App, label + " · " + kind, count, pin != null,
            pin is { Executable:null });
    }).ToArray();

    internal AppSession Select(IEnumerable<string> keys)
    {
        var enabled = keys.ToHashSet(StringComparer.Ordinal);
        return new(Windows.Where(w => enabled.Contains(w.AppKey)).ToArray(),
            Launchers.Where(pin => enabled.Contains(pin.Key)).ToArray());
    }

    internal TaskbarPin[] MissingLaunchers(IEnumerable<WorkspaceWindow> open, bool automatic)
    {
        var running = open.Select(w => w.AppKey).ToHashSet(StringComparer.Ordinal);
        return Launchers.Where(pin => (!automatic || pin.Executable == null) && running.Add(pin.Key)).ToArray();
    }

    internal AppSessionItem[] Missing(IEnumerable<WorkspaceWindow> open)
    {
        var running = open.Select(w => w.AppKey).ToHashSet(StringComparer.Ordinal);
        return Items.Where(item => !running.Contains(item.Key)).ToArray();
    }

    // A non-zero exit can indicate a failure or a deliberate cancellation.
    // A missing window alone says nothing about its process's exit status.
    internal static bool AbnormalExit(bool signalled, bool queried, uint code) =>
        signalled && queried && code != 0;
}
