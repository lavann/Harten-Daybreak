using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Daybreak;

// Workspace files store a URL or a directory, never a command or executable.
internal sealed record WorkspaceTarget(string Kind, string Value, string? ChromeKey = null)
{
    internal const string Web = "Web", Folder = "Folder", Terminal = "Terminal";
    internal const int Limit = 24;
    private static readonly char[] InvalidNames = Path.GetInvalidFileNameChars();

    internal string Label => Kind switch
    {
        Web => "Website", Folder => "Folder", Terminal => "Terminal", _ => "Unknown target"
    };

    // A saved directory may temporarily be unavailable. Validate syntax here
    // and defer all filesystem access until the user actually wants to open it.
    internal bool Valid => TryCreate(Kind, Value, ChromeKey, out _, out _);

    internal static bool TryCreate(string kind, string input, string? chromeKey,
        out WorkspaceTarget? target, out string error)
    {
        target = null;
        if (chromeKey != null && (kind != Web || chromeKey.Length != 64 ||
            !chromeKey.All(char.IsAsciiHexDigitUpper)))
        {
            error = "Choose a valid Chrome profile for the website.";
            return false;
        }
        string? value = kind switch
        {
            Web => WebAddress(input),
            Folder or Terminal => DirectoryPath(input),
            _ => null
        };
        if (value == null)
        {
            error = kind switch
            {
                Web => "Enter a full http or https address without spaces or sign-in details.",
                Folder or Terminal => "Enter an absolute local folder path on a drive.",
                _ => "Choose a website, folder or terminal."
            };
            return false;
        }
        target = new WorkspaceTarget(kind, value, chromeKey);
        error = "";
        return true;
    }

    private static string? WebAddress(string input)
    {
        if (string.IsNullOrEmpty(input) || input.Length > 8192 ||
            !(input.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
              input.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) ||
            input.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '\\' or '"' or '<' or '>') ||
            !Uri.TryCreate(input, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString() ||
            uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.UserInfo.Length != 0 ||
            uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)) return null;

        // Uri.UserInfo is empty for an empty user before '@'. Reject that form
        // too, together with escaped host delimiters and encoded controls.
        int start = input.IndexOf(':') + 3;
        int end = input.IndexOfAny(['/', '?', '#'], start);
        string authority = input[start..(end < 0 ? input.Length : end)];
        if (authority.Contains('@') || authority.Contains('%') || authority.EndsWith(':') ||
            Uri.UnescapeDataString(input).Any(char.IsControl)) return null;
        try
        {
            // Store the same hostname for Unicode and ASCII forms of a domain.
            string canonical = uri.HostNameType == UriHostNameType.Dns && uri.Host != uri.IdnHost
                ? new UriBuilder(uri) { Host = uri.IdnHost }.Uri.AbsoluteUri : uri.AbsoluteUri;
            return canonical.Length <= 8192 ? canonical : null;
        }
        catch (UriFormatException) { return null; }
    }

    private static string? DirectoryPath(string input)
    {
        if (input is not { Length: >= 3 and <= 32767 } || !char.IsAsciiLetter(input[0]) ||
            input[1] != ':' || input[2] is not ('\\' or '/') || input.Any(char.IsControl)) return null;
        string path = Path.TrimEndingDirectorySeparator(input.Replace('/', '\\'));
        if (path.Length > 3)
        {
            foreach (string part in path[3..].Split('\\'))
            {
                if (part.Length is 0 or > 255 || part.EndsWith('.') || part.EndsWith(' ') ||
                    part.IndexOfAny(InvalidNames) >= 0) return null;
                // Windows device names remain special even with an extension.
                string stem = part.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
                if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                    (stem.Length == 4 && stem[..3] is "COM" or "LPT" && "0123456789¹²³".Contains(stem[3])))
                    return null;
            }
        }
        return char.ToUpperInvariant(path[0]) + path[1..];
    }

    internal static bool Same(WorkspaceTarget left, WorkspaceTarget right) =>
        TryCreate(left.Kind, left.Value, left.ChromeKey, out var a, out _) &&
        TryCreate(right.Kind, right.Value, right.ChromeKey, out var b, out _) &&
        SameAction(a!, b!);

    private static bool SameAction(WorkspaceTarget a, WorkspaceTarget b) =>
        a.Kind == b.Kind && a.ChromeKey == b.ChromeKey &&
        string.Equals(a.Value, b.Value, a.Kind == Web ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    internal static bool ValidSet(WorkspaceTarget[]? items)
    {
        if (items == null || items.Length > Limit) return false;
        var normalized = new WorkspaceTarget[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            if (item == null || !TryCreate(item.Kind, item.Value, item.ChromeKey, out var target, out _)) return false;
            normalized[i] = target!;
            for (int j = 0; j < i; j++)
                if (SameAction(normalized[i], normalized[j])) return false;
        }
        return true;
    }

    internal static bool AvailableFolder(string path)
    {
        if (DirectoryPath(path) is not { } value) return false;
        try
        {
            if (new DriveInfo(value[..3]).DriveType != DriveType.Fixed) return false;
            // Walk from the root so no child of a junction or symlink is probed.
            static bool OrdinaryDirectory(string name) =>
                (File.GetAttributes(name) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;
            string current = value[..3];
            if (!OrdinaryDirectory(current)) return false;
            foreach (string part in value[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                if (!OrdinaryDirectory(current)) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Security.SecurityException) { return false; }
    }

    internal ProcessStartInfo? StartInfo()
    {
        if (ChromeKey != null || !TryCreate(Kind, Value, null, out var item, out _)) return null;
        string value = item!.Value;
        if (Kind == Web) return new ProcessStartInfo(value) { UseShellExecute = true, Verb = "open" };
        if (!AvailableFolder(value)) return null;
        if (Kind == Folder) return new ProcessStartInfo(value) { UseShellExecute = true, Verb = "open" };
        string shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        return new ProcessStartInfo(shell)
        {
            UseShellExecute = false, WorkingDirectory = value,
            ArgumentList = { "-NoLogo", "-NoProfile", "-NoExit" }
        };
    }
}
