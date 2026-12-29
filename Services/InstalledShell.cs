using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Daybreak;

internal static class InstalledShell
{
    // These shortcuts remain available while AppsFolder loads, or when the
    // Windows application catalogue is unavailable. Never run the query text.
    private static readonly InstalledApp[] Utilities =
    [
        new("system:charmap", "Character Map", "Windows", "\uE8D2"),
        new("system:msinfo32", "System Information", "Windows", "\uE946")
    ];

    internal static string? UtilityPath(string id) => id switch
    {
        "charmap" => Path.Combine(Environment.SystemDirectory, "charmap.exe"),
        "msinfo32" => Path.Combine(Environment.SystemDirectory, "msinfo32.exe"),
        _ => null
    };

    internal static InstalledApp[] SystemApps() =>
        Utilities.Where(app => File.Exists(UtilityPath(app.Id["system:".Length..]))).ToArray();

    internal static Process? LaunchUtility(string id)
    {
        if (UtilityPath(id) is not string path || !Path.IsPathFullyQualified(path) || !File.Exists(path)) return null;
        try
        {
            return Process.Start(new ProcessStartInfo(path)
                { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or
            UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    internal static bool AllowedIdentity(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        string name = Path.GetFileName(value.Trim()).ToUpperInvariant();
        return name is not ("" or "EXPLORER" or "EXPLORER.EXE" or "FILE EXPLORER" or "WINDOWS EXPLORER" or
            "MICROSOFT.WINDOWS.EXPLORER" or "DAYBREAK" or "DAYBREAK.EXE" or "HARTEN DAYBREAK" or
            "HARTEN.DAYBREAK" or "HARTEN.DAYBREAK.EXE") &&
            !name.StartsWith("MICROSOFT.WINDOWS.EXPLORER_", StringComparison.Ordinal) &&
            !name.StartsWith("MICROSOFT.WINDOWS.EXPLORER!", StringComparison.Ordinal);
    }

    internal static bool AllowedApp(InstalledApp app) => app.Id != "builtin:explorer" && AllowedIdentity(app.Name);

    // Check the selected local Start shortcut before passing the original link
    // to Windows. Folder shortcuts can otherwise bring Explorer back. Do not
    // resolve missing links, open arbitrary documents or reconstruct arguments.
    internal static bool AppShortcut(string shortcut) => ShortcutProgram(shortcut) != null;

    internal static string? ShortcutProgram(string shortcut)
    {
        var link = (IShellLink)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(shortcut, 0);
            var path = new StringBuilder(260);
            if (link.GetPath(path, path.Capacity, 0, 4) != 0) return null; // SLGP_RAWPATH
            string file = Environment.ExpandEnvironmentVariables(path.ToString());
            return LocalProgram(file) && new DriveInfo(Path.GetPathRoot(file)!).DriveType == DriveType.Fixed &&
                File.Exists(file) ? file : null;
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    internal static bool LocalProgram(string file) => file.Length > 3 && char.IsAsciiLetter(file[0]) &&
        file[1] == ':' && !file.AsSpan(2).Contains(':') && Path.IsPathFullyQualified(file) &&
        Path.GetExtension(file).Equals(".exe", StringComparison.OrdinalIgnoreCase) && AllowedIdentity(file);

    internal static InstalledApp[] Search(IReadOnlyList<InstalledApp> apps, string query, IReadOnlySet<string> pinned)
    {
        query = query.Trim();
        int Score(InstalledApp app) => query.Length == 0 ? 1 :
            app.Name.Equals(query, StringComparison.OrdinalIgnoreCase) ||
            (app.Id.StartsWith("system:", StringComparison.Ordinal) &&
                app.Id["system:".Length..].Equals(query, StringComparison.OrdinalIgnoreCase))
                ? int.MaxValue : FileMatcher.NameScore(app.Name, query);
        return apps.Select(app => (App: app, Score: Score(app))).Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score).ThenByDescending(x => pinned.Contains(x.App.Id))
            .ThenBy(x => x.App.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.App.Id, StringComparer.Ordinal).Select(x => x.App).ToArray();
    }

    internal static string Key(LiveWindow row) => "window:" + row.Info.SessionKey;

    internal static LiveWindow? Resolve(IReadOnlyList<LiveWindow> windows, string key, nint handle, uint pid) =>
        handle == 0 || pid == 0 || pid == Environment.ProcessId ? null :
        windows.FirstOrDefault(row => row.Handle == handle && row.ProcessId == pid && row.ProcessStarted > 0 &&
            !string.IsNullOrEmpty(row.Info.SessionKey) && Key(row) == key);

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,
            int capacity, nint findData, uint flags);
    }
}
