using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Daybreak;

// A Files address is the only opt-in. The search index, workspace and
// favourites validators continue to accept local paths only.
internal static partial class FileShares
{
    internal static bool IsShare(string? path) =>
        path != null && (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal));

    internal static string LabelFor(string path)
    {
        if (!IsShare(path)) return path.Length == 3 ? path : Path.GetFileName(path);
        string full = Address(path);
        return full[(full.LastIndexOf('\\') + 1)..];
    }

    // Only an explicitly entered address may represent a server. Normalize
    // remains stricter for all filesystem calls, including transfer targets.
    internal static bool IsServer(string? path) =>
        path is {Length:>2} && IsShare(path) && path.AsSpan(2).IndexOfAny('\\','/')<0;

    internal static string Address(string input)
    {
        if(!IsShare(input))
        {
            if(input is {Length:>=7 and <=15} && input.Count(c=>c=='.')==3 &&
               System.Net.IPAddress.TryParse(input,out var ip) && ip.ToString()==input)
                return @"\\"+input;
            return FileBrowser.Normalize(input);
        }
        var path=input.Replace('/','\\');
        if(path.EndsWith('\\'))path=path[..^1];
        if(!IsServer(path))return Normalize(input);
        // Reuse the exact UNC host validation without accessing a test share.
        _=Normalize(path+@"\Disk");
        return path;
    }

    internal static string? Parent(string path)
    {
        var full=Address(path);
        if(IsServer(full))return null;
        var parent=Path.GetDirectoryName(full);
        return parent==null && IsShare(full)?full[..full.IndexOf('\\',2)]:parent;
    }

    internal static string Normalize(string path)
    {
        if (!IsShare(path)) return FileBrowser.Normalize(path);
        const string invalid = @"Enter a shared folder such as \\server\share or \\server\share\folder.";
        if (path.Length is < 5 or > 32758) throw new ArgumentException(invalid);
        path = path.Replace('/', '\\');
        if (path.EndsWith('\\')) path = path[..^1];
        // Apply the local browser's component checks before *any* network
        // call. Reject device namespaces, user info, WebDAV and named pipes.
        int split = path.IndexOf('\\', 2);
        if (split < 3 || split >= path.Length - 1 || path.EndsWith('\\') ||
            !WorkspaceTarget.TryCreate(WorkspaceTarget.Folder, @"C:\" + path[2..], null, out _, out _))
            throw new ArgumentException(invalid);
        string server = path[2..split];
        if (server.Length > 253 || server.Split('.').Any(label =>
            label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-' ||
            label.Any(c => !char.IsLetterOrDigit(c) && c is not ('-' or '_'))))
            throw new ArgumentException(invalid);
        string share = path[(split + 1)..].Split('\\', 2)[0];
        if (share.ToUpperInvariant() is "IPC$" or "PIPE" or "MAILSLOT" ||
            path.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            throw new ArgumentException(invalid);
        return path;
    }

    // Inspect the local DOS device namespace and persisted drive letters.
    // Do not query network providers or volume labels just to draw the sidebar.
    internal static string[] MappedRoots()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var roots = new List<string>();
        for (char drive = 'A'; drive <= 'Z'; drive++)
        {
            string root = drive + @":\";
            if (IsMapped(root)) roots.Add(root);
        }
        return roots.ToArray();
    }

    internal static bool IsMapped(string? path)
    {
        if (IsShare(path)) return true;
        if (!OperatingSystem.IsWindows() || path is not { Length: >= 3 } || path[1] != ':' || !char.IsAsciiLetter(path[0])) return false;
        var device = new StringBuilder(2048);
        if (QueryDosDeviceW(path[..2], device, device.Capacity) > 0)
        {
            string value = device.ToString();
            return value.StartsWith(@"\Device\Mup\", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith(@"\Device\LanmanRedirector\", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith(@"\Device\WebDavRedirector\", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith(@"\Device\RdpDr\", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith(@"\??\UNC\", StringComparison.OrdinalIgnoreCase);
        }
        try
        {
            using var remembered = Registry.CurrentUser.OpenSubKey(@"Network\" + char.ToUpperInvariant(path[0]));
            return remembered != null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        { return false; }
    }

    internal static string ForNavigation(string input)
    {
        string path = Address(input);
        if (IsShare(path) || (!IsMapped(path) && new DriveInfo(path[..3]).DriveType != DriveType.Network)) return path;
        var address = new StringBuilder(32768);
        int size = address.Capacity;
        if (WNetGetConnectionW(path[..2], address, ref size) != 0 || !IsShare(address.ToString()))
            throw new IOException("Reconnect the mapped drive in Windows or enter the share address.");
        return CombineMapping(path, address.ToString());
    }

    internal static string CombineMapping(string drivePath, string share)
    {
        if (!IsShare(share)) throw new ArgumentException("Choose a Windows network share.");
        string local = FileBrowser.Normalize(drivePath);
        string root = Normalize(share);
        return local.Length == 3 ? root : Normalize(Path.Join(root, local[3..]));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint QueryDosDeviceW(string name, StringBuilder target, int length);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int WNetGetConnectionW(string localName, StringBuilder remoteName, ref int size);
}
