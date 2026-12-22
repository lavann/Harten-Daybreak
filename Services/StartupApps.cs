using Microsoft.Win32;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace Daybreak;

internal sealed record StartupItem(string Id, string Name, string Source, string Scope, bool? Enabled,
    bool CanChange, string? Reason = null)
{
    // Never retain a Run command or shortcut contents on a display row.
    internal string Stamp { get; init; } = "";
}
internal sealed record StartupSnapshot(IReadOnlyList<StartupItem> Items, string? Warning = null);
internal sealed record StartupResult(bool Success, string Message);

internal static class StartupApps
{
    private static StartupCatalog Windows => new(Registry.CurrentUser, Registry.LocalMachine,
        Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));

    internal static StartupSnapshot Read() => Windows.Read();
    internal static StartupResult SetEnabled(StartupItem item, bool enabled) => Windows.SetEnabled(item, enabled);
}

// Only the separate Explorer approval is writable. The registration itself is
// never created, deleted, moved, executed or modified. Treat unrecognised formats
// as Windows-managed because this binary layout is not a public Windows API.
internal sealed class StartupCatalog(RegistryKey user, RegistryKey machine, string personalFolder, string commonFolder)
{
    private const string Root = @"Software\Microsoft\Windows\CurrentVersion\";
    private const string Approval = Root + @"Explorer\StartupApproved\";
    private const string Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Personal = "This user", Shared = "All users", Folder = "Startup folder";
    private const string Changed = "This entry changed. Refresh and check it again.";
    private const string WindowsOnly = "Use Windows Startup settings for this entry.";

    private static string Digest(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(text)));

    internal static StartupItem Describe(string name, string source, bool mine, string identity, byte[]? approval)
    {
        string scope = mine ? Personal : Shared;
        uint? flag = approval switch
        {
            null => 2,
            { Length: 12 } => BinaryPrimitives.ReadUInt32LittleEndian(approval),
            _ => null
        };
        bool? enabled = flag switch { 2 or 6 => true, 3 or 7 => false, _ => null };
        bool simple = flag is 2 or 3 && (flag != 2 || approval == null ||
            BinaryPrimitives.ReadInt64LittleEndian(approval.AsSpan(4)) == 0);
        bool safeName = name.Length is > 0 and <= 260 && name.Trim() == name &&
            name.IndexOfAny(['\\', '/', ':', '"', '=', '|', '<', '>']) < 0 &&
            !name.Contains(" --", StringComparison.Ordinal) && !name.Contains(".exe ", StringComparison.OrdinalIgnoreCase) &&
            !name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format);
        string? reason = !mine ? "Shared by all users. Use Windows Startup settings." :
            !safeName || identity.Length == 0 || !simple || source is not ("Run" or Folder) ? WindowsOnly : null;
        var label = safeName ? name : "Unrecognised startup item";
        return new StartupItem(Digest($"{scope}\0{source}\0{name}"), label, source, scope, enabled, reason == null, reason)
        {
            Stamp = Digest(identity + "\0" + (approval == null ? "missing" : Convert.ToHexString(approval)))
        };
    }

    internal static byte[] ApprovalValue(bool enabled, DateTime utc)
    {
        var value = new byte[12];
        value[0] = enabled ? (byte)2 : (byte)3;
        if (!enabled) BinaryPrimitives.WriteInt64LittleEndian(value.AsSpan(4), utc.ToFileTimeUtc());
        return value;
    }

    private static byte[]? State(RegistryKey? approvals, string name)
    {
        if (approvals == null) return null;
        var missing = new object();
        object? raw = approvals.GetValue(name, missing, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (ReferenceEquals(raw, missing))
            return approvals.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase) ? [] : null;
        return raw is byte[] bytes && approvals.GetValueKind(name) == RegistryValueKind.Binary ? bytes : [];
    }

    private static bool Inaccessible(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException;

    private static string RunIdentity(RegistryKey key, string name)
    {
        object? raw = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (raw is not string command || string.IsNullOrWhiteSpace(command)) return "";
        var kind = key.GetValueKind(name);
        return kind is RegistryValueKind.String or RegistryValueKind.ExpandString ? Digest(kind + "\0" + command) : "";
    }

    private static string FileIdentity(FileInfo file)
    {
        if (!file.Exists || (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint |
            FileAttributes.Offline | FileAttributes.System | FileAttributes.Hidden)) != 0) return "";
        var metadata = $"{file.CreationTimeUtc.Ticks}/{file.LastWriteTimeUtc.Ticks}/{file.Length}";
        if (file.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) return metadata;
        if (!file.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || file.Length is <= 0 or > 1048576) return "";
        using var stream = file.OpenRead();
        return metadata + "/" + Convert.ToHexString(SHA256.HashData(stream));
    }

    internal StartupSnapshot Read()
    {
        var items = new List<StartupItem>();
        bool incomplete = false;
        foreach (bool mine in new[] { true, false })
        {
            var hive = mine ? user : machine;
            foreach (var source in new[] { "Run", "Run (32-bit)", Folder })
            {
                if (mine && source == "Run (32-bit)") continue;
                try
                {
                    var bucket = source == Folder ? "StartupFolder" : source == "Run" ? "Run" : "Run32";
                    using var approvals = hive.OpenSubKey(Approval + bucket);
                    void Add(string name, Func<string> identity)
                    {
                        try { items.Add(Describe(name, source, mine, identity(), State(approvals, name))); }
                        catch (Exception ex) when (Inaccessible(ex)) { incomplete = true; }
                    }
                    if (source == Folder)
                    {
                        string path = mine ? personalFolder : commonFolder;
                        if (string.IsNullOrEmpty(path)) continue;
                        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
                            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        { incomplete = true; continue; }
                        foreach (var file in new DirectoryInfo(path).EnumerateFiles())
                        {
                            if (file.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                            Add(file.Name, () => FileIdentity(file));
                        }
                    }
                    else
                    {
                        using var key = hive.OpenSubKey(source == "Run" ? Root + "Run" : Run32);
                        if (key == null) continue;
                        foreach (string name in key.GetValueNames())
                            if (name.Length != 0) Add(name, () => RunIdentity(key, name));
                    }
                }
                catch (Exception ex) when (Inaccessible(ex)) { incomplete = true; }
            }
        }
        return new(items.OrderByDescending(i => i.CanChange).ThenByDescending(i => i.Enabled)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            incomplete ? "Some startup entries could not be read. Check Windows Startup settings." : null);
    }

    internal static bool Matches(StartupItem item, StartupItem? current, bool enabled) =>
        item.CanChange && item.Enabled == !enabled && item.Scope == Personal && item.Source is "Run" or Folder &&
        item.Stamp.Length > 0 && item == current;

    internal StartupResult SetEnabled(StartupItem item, bool enabled)
    {
        if (!Matches(item, item, enabled)) return new(false, WindowsOnly);
        try
        {
            // Re-read registration and approval after confirmation. Never use a display
            // name to construct a path unless it matched a fresh, eligible entry.
            var current = Read().Items.FirstOrDefault(i => i.Id == item.Id);
            if (!Matches(item, current, enabled)) return new(false, Changed);
            bool folder = item.Source == Folder;
            string keyName = Approval + (folder ? "StartupFolder" : "Run");
            using var approvals = user.CreateSubKey(keyName, writable: true);
            if (approvals == null) return new(false, WindowsOnly);
            string identity;
            if (folder) identity = FileIdentity(new FileInfo(Path.Combine(personalFolder, item.Name)));
            else
            {
                using var key = user.OpenSubKey(Root + "Run");
                if (key == null) return new(false, Changed);
                identity = RunIdentity(key, item.Name);
            }
            if (!Matches(item, Describe(item.Name, item.Source, true, identity, State(approvals, item.Name)), enabled))
                return new(false, Changed);
            byte[] value = ApprovalValue(enabled, DateTime.UtcNow);
            approvals.SetValue(item.Name, value, RegistryValueKind.Binary);
            if (State(approvals, item.Name) is not { } saved || !saved.SequenceEqual(value))
                return new(false, "Couldn’t verify this change. Check Windows Startup settings.");
            return new(true, enabled ? "Enabled for your next sign-in." : "Disabled for your next sign-in.");
        }
        catch (Exception ex) when (Inaccessible(ex))
        {
            return new(false, "Couldn’t confirm the change. Check Windows Startup settings.");
        }
    }
}
