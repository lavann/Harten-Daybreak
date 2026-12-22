using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace Daybreak;

// A snapshot is never permission to open a page, folder or terminal. Only
// exact rows confirmed in the current review may reach the launch callbacks.
internal sealed record ProjectLaunch(WorkspaceTarget[] Requested, WorkspaceTarget[] Sent)
{
    internal static readonly ProjectLaunch Empty = new([], []);
    internal bool Complete => Requested.Length == Sent.Length;
    internal string Summary => Requested.Length == 0 ? "" :
        $"{Sent.Length} of {Requested.Length} project items requested";

    internal static string Describe(IReadOnlyList<WorkspaceTarget> items) =>
        string.Join(" · ", items.GroupBy(t => t.Label).Select(g =>
            $"{g.Count()} {g.Key.ToLowerInvariant()}{(g.Count() == 1 ? "" : "s")}"));

    internal static ProjectLaunch Open(Workspace saved, WorkspaceTarget[] selected, bool privacy,
        Func<WorkspaceTarget, bool> openItem, Func<string, WorkspaceTarget[], bool> openPages,
        CancellationToken token = default)
    {
        if (privacy || selected.Length == 0) return Empty;
        if (!saved.Valid || !WorkspaceTarget.ValidSet(selected) || selected.Any(i => !saved.ProjectItems.Contains(i)))
            throw new InvalidDataException("Review the saved project items again.");

        var sent = new List<WorkspaceTarget>();
        var profiles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in selected)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (item.ChromeKey is not string key)
                {
                    if (openItem(item)) sent.Add(item);
                }
                else if (profiles.Add(key))
                {
                    var pages = selected.Where(p => p.ChromeKey == key).ToArray();
                    if (openPages(key, pages)) sent.AddRange(pages);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or
                ArgumentException or InvalidOperationException or NotSupportedException or System.Security.SecurityException)
            {
                // Continue independently. Never retry with a different profile
                // or expose a command line, URL or local path in a notification.
            }
        }
        return new(selected, sent.ToArray());
    }

    internal static bool Start(ProcessStartInfo? info)
    {
        if (info == null) return false;
        using var process = Process.Start(info);
        // Explorer may reuse a process without returning a handle.
        return info.UseShellExecute || process != null;
    }

    // A default-browser request has no known window identity. Give the shell
    // a chance to open it before requesting another browser from the catalogue.
    internal bool AwaitBrowser(IEnumerable<WorkspaceWindow> missing) =>
        Sent.Any(t => t.Kind == WorkspaceTarget.Web && t.ChromeKey == null) &&
        missing.Any(w => w.App is ChromeProfiles.Browser or "Microsoft Edge" or "Firefox" or "brave" or "opera" or "vivaldi"
            && !Requested.Any(t => Supplies(w, t)));

    internal static bool Supplies(WorkspaceWindow window, WorkspaceTarget target) => target.Kind switch
    {
        WorkspaceTarget.Web => window.App == ChromeProfiles.Browser && target.ChromeKey == window.AppKey,
        WorkspaceTarget.Folder => window.App == "File Explorer",
        WorkspaceTarget.Terminal => window.App is "Windows Terminal" or "Windows PowerShell" or "powershell" or "conhost",
        _ => false
    };
}
