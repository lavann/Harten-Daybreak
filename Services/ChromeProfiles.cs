using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Daybreak;

// Normal Chrome windows on Windows have an AppUserModelID per profile. The
// generic Windows Start entry lacks this suffix. Recompute the same keys as
// WorkspaceWindows from installed profiles, including for v0.8.0 snapshots.
// https://github.com/chromium/chromium/blob/main/chrome/browser/shell_integration_win.cc
internal static class ChromeProfiles
{
    internal const string Browser = "Google Chrome";
    private static readonly Regex DirectoryName = new(@"\A(?:Default|Profile [1-9][0-9]{0,8})\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex StableId = new(@"\AChrome(?:\.[A-Z2-7]{26})?\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    internal static bool ValidFolder(string value) => DirectoryName.IsMatch(value);
    internal static bool IsBrowserId(string id) => StableId.IsMatch(id);

    internal static List<WorkspaceWindow> Missing(IEnumerable<WorkspaceWindow> saved, IEnumerable<WorkspaceWindow> open)
    {
        var seen = open.Select(w => w.AppKey).ToHashSet(StringComparer.Ordinal);
        return saved.Where(w => seen.Add(w.AppKey)).ToList();
    }

    internal static Dictionary<string,string> Index(string root, string baseId)
    {
        var matches = new Dictionary<string,string>(StringComparer.Ordinal);
        if (!IsBrowserId(baseId)) return matches;
        try
        {
            var parent = new DirectoryInfo(root);
            if (!parent.Exists || parent.Name != "User Data" || parent.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return matches;
            foreach (var child in parent.EnumerateDirectories())
            {
                string name = child.Name;
                if (!ValidFolder(name) || (child.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    !File.Exists(Path.Combine(child.FullName, "Preferences"))) continue;
                string model = name == "Default" ? baseId : baseId + ".UserData." + name.Replace(" ", "");
                string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("id:" + model.ToUpperInvariant())));
                matches[key] = name;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { matches.Clear(); }
        return matches;
    }

    // Never accept an executable path or flags from a workspace. Only use standard
    // installed Stable locations and existing profile directories. No history,
    // cookies, saved logins or profile file contents are read.
    internal static Dictionary<string,string> Discover(IEnumerable<string> registeredIds)
    {
        var folders = new Dictionary<string,string>();
        try
        {
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var policy = hive.OpenSubKey(@"Software\Policies\Google\Chrome");
                if (policy?.GetValue("UserDataDir") is string custom && !string.IsNullOrWhiteSpace(custom)) return folders;
            }
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!Path.IsPathFullyQualified(local)) return folders;
            var root = Path.Combine(local, "Google", "Chrome", "User Data");
            foreach (var id in registeredIds.Where(IsBrowserId).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var exe = Executable(id);
                if (exe == null) continue;
                foreach (var pair in Index(root, id)) folders[pair.Key] = pair.Value;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or Win32Exception)
        { folders.Clear(); }
        return folders;
    }

    private static string? Executable(string id)
    {
        Environment.SpecialFolder[] roots = id.Equals("Chrome", StringComparison.OrdinalIgnoreCase)
            ? [Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86]
            : [Environment.SpecialFolder.LocalApplicationData];
        foreach (var folder in roots)
        {
            var parent = Environment.GetFolderPath(folder);
            if (!Path.IsPathFullyQualified(parent)) continue;
            string exe = Path.Combine(parent, "Google", "Chrome", "Application", "chrome.exe");
            if (!File.Exists(exe) || File.GetAttributes(exe).HasFlag(FileAttributes.ReparsePoint)) continue;
            var version = FileVersionInfo.GetVersionInfo(exe);
            if (version.ProductName == Browser && version.CompanyName == "Google LLC" &&
                string.Equals(version.OriginalFilename, "chrome.exe", StringComparison.OrdinalIgnoreCase)) return exe;
        }
        return null;
    }

    internal static ProcessStartInfo StartInfo(string exe, string name)
    {
        if (!ValidFolder(name)) throw new ArgumentException("Invalid Chrome profile.", nameof(name));
        var info = new ProcessStartInfo(exe) { UseShellExecute = false };
        info.ArgumentList.Add("--profile-directory=" + name);
        info.ArgumentList.Add("--new-window");
        info.ArgumentList.Add("about:blank");
        return info;
    }

    internal static bool Open(WorkspaceWindow target, IEnumerable<string> registeredIds) =>
        target.App == Browser && Open(target.AppKey, registeredIds);

    internal static bool Open(string appKey, IEnumerable<string> registeredIds)
    {
        try
        {
            foreach (string id in registeredIds.Where(IsBrowserId))
            {
                if (!Discover([id]).TryGetValue(appKey, out var name) || Executable(id) is not { } exe)
                    continue;
                using var process = Process.Start(StartInfo(exe, name));
                return process != null;
            }
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException or
                                    InvalidOperationException or ArgumentException) { }
        return false;
    }

    // Only the reviewed page list can supply URLs. A normal saved window
    // continues to use the separate blank-window path above.
    internal static ProcessStartInfo? PageStartInfo(string exe, string name, string key,
        IReadOnlyList<WorkspaceTarget> pages, bool newWindow)
    {
        if (!ValidFolder(name) || string.IsNullOrEmpty(key) || pages.Count is 0 or > WorkspaceTarget.Limit)
            return null;
        var info = new ProcessStartInfo(exe) { UseShellExecute = false };
        info.ArgumentList.Add("--profile-directory=" + name);
        if (newWindow) info.ArgumentList.Add("--new-window");
        foreach (var page in pages)
        {
            if (page.ChromeKey != key || page.Kind != WorkspaceTarget.Web ||
                !WorkspaceTarget.TryCreate(page.Kind, page.Value, key, out var normalized, out _)) return null;
            info.ArgumentList.Add(normalized!.Value);
        }
        return info.ArgumentList.Sum(a => a.Length + 3) + exe.Length < 32760 ? info : null;
    }

    internal static ProcessStartInfo? Pages(string key, IReadOnlyList<WorkspaceTarget> pages,
        IEnumerable<string> registeredIds, bool newWindow)
    {
        foreach (string id in registeredIds.Where(IsBrowserId))
            if (Discover([id]).TryGetValue(key, out var name) && Executable(id) is { } exe)
                return PageStartInfo(exe, name, key, pages, newWindow);
        return null;
    }
}
