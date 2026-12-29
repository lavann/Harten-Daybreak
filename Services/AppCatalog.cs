using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Daybreak;

internal sealed record InstalledApp(string Id, string Name, string Source, string Glyph);

internal static class AppCatalog
{
    // Keep launch material in this process. Only opaque, stable IDs belong in a profile.
    private sealed record Entry(InstalledApp App, byte[]? ShellId, string? Path, string? WindowKey = null,
        string? ChromeModel = null, bool ShellAllowed = true);
    private sealed record Catalog(Dictionary<string, Entry> Entries, IReadOnlyList<InstalledApp> Apps, long Created);
    private static readonly object Gate = new();
    private static Catalog? _current;
    private static Task<IReadOnlyList<InstalledApp>>? _loading;

    internal static Task<IReadOnlyList<InstalledApp>> GetAsync(CancellationToken token, bool refresh = false)
    {
        if (token.IsCancellationRequested) return Task.FromCanceled<IReadOnlyList<InstalledApp>>(token);
        lock (Gate)
        {
            if (_loading != null) return _loading.WaitAsync(token);
            if (!refresh && _current is { } cached && Stopwatch.GetElapsedTime(cached.Created) < TimeSpan.FromMinutes(3))
                return Task.FromResult(cached.Apps);

            // Concurrent callers share a scan. Closing one picker only cancels its own wait.
            var result = new TaskCompletionSource<IReadOnlyList<InstalledApp>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker = new Thread(() => Load(result)) { Name = "Daybreak app catalog", IsBackground = true };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            _loading = result.Task;
            return _loading.WaitAsync(token);
        }
    }

    private static void Load(TaskCompletionSource<IReadOnlyList<InstalledApp>> completion)
    {
        using var cpuScope = DaybreakCpu.Measure(CpuArea.Catalogue);
        Catalog? snapshot = null;
        try
        {
            var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
            try { ReadApps(entries); }
            catch (Exception ex) when (Unavailable(ex)) { /* The local shortcuts still work without Explorer. */ }

            // AppsFolder is authoritative. Fill gaps in its display names from local
            // links, preserving distinct shell identities even when names coincide.
            var names = entries.Values.Select(item => item.App.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            ReadShortcuts(Environment.SpecialFolder.StartMenu, "My shortcuts", entries, names);
            ReadShortcuts(Environment.SpecialFolder.CommonStartMenu, "All users", entries, names);
            foreach (var entry in entries.Values) names.Add(entry.App.Name);

            void BuiltIn(string key, string name, string path)
            {
                if (names.Contains(name) || (key != "settings" && (!Path.IsPathFullyQualified(path) || !File.Exists(path)))) return;
                var app = new InstalledApp("builtin:" + key, name, "Windows", Glyph(name));
                entries.Add(app.Id, new Entry(app, null, path));
            }
            string system = Environment.SystemDirectory;
            BuiltIn("explorer", "File Explorer", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
            BuiltIn("notepad", "Notepad", Path.Combine(system, "notepad.exe"));
            BuiltIn("calc", "Calculator", Path.Combine(system, "calc.exe"));
            BuiltIn("taskmgr", "Task Manager", Path.Combine(system, "Taskmgr.exe"));
            BuiltIn("settings", "Settings", "ms-settings:");

            var apps = entries.Values.Select(e => e.App)
                .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(app => app.Id, StringComparer.Ordinal).ToArray();
            snapshot = new Catalog(entries, Array.AsReadOnly(apps), Stopwatch.GetTimestamp());
        }
        catch (Exception)
        {
            // Never let a shell extension or unavailable profile terminate the UI.
            // If the entire scan fails keep the previous catalog and allow a retry.
        }
        finally
        {
            lock (Gate)
            {
                if (snapshot != null) _current = snapshot;
                _loading = null;
                completion.TrySetResult(_current?.Apps ?? Array.Empty<InstalledApp>());
            }
        }
    }

    private static string Id(string prefix, string identity) =>
        prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToUpperInvariant())));

    private static string Glyph(string name) => name.ToUpperInvariant() switch
    {
        "FILE EXPLORER" => "\uE8B7", "NOTEPAD" => "\uE70B", "CALCULATOR" => "\uE8EF",
        "TASK MANAGER" => "\uE9D9", "SETTINGS" => "\uE713", "CHATGPT" or "CODEX" => "\uE8BD",
        "TERMINAL" or "WINDOWS TERMINAL" or "COMMAND PROMPT" => "\uE756",
        "MICROSOFT EDGE" or "FIREFOX" or "GOOGLE CHROME" => "\uE774",
        "PHOTOS" or "PAINT" => "\uEB9F", "CLOCK" => "\uE823", "CAMERA" => "\uE722",
        _ => "\uE8A7"
    };

    private static void ReadApps(Dictionary<string, Entry> entries)
    {
        // FOLDERID_AppsFolder (shell:AppsFolder) includes packaged and desktop apps.
        Guid folder = new("1E87508D-89C2-42F0-8A7E-645A0F50CA58");
        Guid enumerate = new("94F60519-2850-4924-AA5A-D15E84868039"); // BHID_EnumItems
        if (CoInitializeEx(0, 2) < 0) return;
        try
        {
            if (SHGetKnownFolderItem(in folder, 0, 0, typeof(IShellItem).GUID, out var root) < 0) return;
            try
            {
                if (root.BindToHandler(0, in enumerate, typeof(IEnumShellItems).GUID, out var items) < 0) return;
                try
                {
                    while (items.Next(1, out var item, out _) == 0)
                    {
                        try { AddItem(item, entries); }
                        catch (Exception ex) when (Unavailable(ex)) { /* Skip an unavailable item. */ }
                        finally { Marshal.ReleaseComObject(item); }
                    }
                }
                finally { Marshal.ReleaseComObject(items); }
            }
            finally { Marshal.ReleaseComObject(root); }
        }
        finally { CoUninitialize(); }
    }

    private static void AddItem(IShellItem item, Dictionary<string, Entry> entries)
    {
        const uint hidden = 0x80000, parentRelativeParsing = 0x80018001;
        if (item.GetAttributes(hidden, out var attributes) >= 0 && (attributes & hidden) != 0) return;
        if (item.GetDisplayName(0, out string name) < 0 || string.IsNullOrWhiteSpace(name) ||
            item.GetDisplayName(parentRelativeParsing, out string identity) < 0 || string.IsNullOrWhiteSpace(identity)) return;
        string id = Id("app:", identity);
        if (entries.ContainsKey(id) || SHGetIDListFromObject(item, out nint list) < 0 || list == 0) return;
        try
        {
            // A copy of the absolute shell identifier survives the worker apartment.
            // No shortcut resolution, icons, executable paths or arguments are needed.
            uint size = ILGetSize(list);
            if (size is < 3 or > 65536) return;
            byte[] bytes = new byte[size];
            Marshal.Copy(list, bytes, 0, bytes.Length);
            var app = new InstalledApp(id, name, "Start", Glyph(name));
            var windowKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("id:" + identity.ToUpperInvariant())));
            entries.Add(id, new Entry(app, bytes, null, windowKey,
                ChromeProfiles.IsBrowserId(identity) ? identity : null, InstalledShell.AllowedIdentity(identity)));
        }
        finally { Marshal.FreeCoTaskMem(list); }
    }

    private static bool LocalDirectory(DirectoryInfo? dir)
    {
        if (dir == null || dir.FullName.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(dir.Root.FullName).DriveType != DriveType.Fixed) return false;
        for (; dir != null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }

    private static void ReadShortcuts(Environment.SpecialFolder folder, string source,
        Dictionary<string, Entry> entries, HashSet<string> names)
    {
        try
        {
            string root = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
            if (!Path.IsPathFullyQualified(root) || !LocalDirectory(new DirectoryInfo(root))) return;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true, MaxRecursionDepth = 16, IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
            };
            foreach (string path in Directory.EnumerateFiles(root, "*.lnk", options))
            {
                string name = Path.GetFileNameWithoutExtension(path);
                if (string.IsNullOrWhiteSpace(name) || names.Contains(name)) continue;
                var app = new InstalledApp(Id("lnk:", path), name, source, Glyph(name));
                entries.TryAdd(app.Id, new Entry(app, null, path));
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { /* The other Start menu may still be accessible. */ }
    }

    // Only a Windows catalogue item with the same native app identity may be
    // reopened. Explicit project items are handled separately after review.
    internal static string[] ChromeModels()
    {
        lock (Gate)
            return _current?.Entries.Values.Select(e => e.ChromeModel).OfType<string>().ToArray() ?? [];
    }

    internal static InstalledApp? ForWindow(string appKey)
    {
        lock (Gate)
            return _current?.Entries.Values.FirstOrDefault(e => e.WindowKey == appKey && e.ShellId != null)?.App;
    }

    // A copy for rendering a closed pinned application's system icon. The
    // caller never gets the catalogue's launch buffer or a private path.
    internal static byte[]? IconId(string appKey, string? catalogId, bool chromeProfile)
    {
        lock (Gate)
            return _current?.Entries.Values.FirstOrDefault(e => chromeProfile ? e.ChromeModel != null :
                e.WindowKey == appKey && e.App.Id == catalogId)?.ShellId?.ToArray();
    }

    internal readonly record struct IconKey(string Id, long Generation);

    internal static IconKey? IconFor(string id)
    {
        if (id.StartsWith("system:", StringComparison.Ordinal))
            return InstalledShell.UtilityPath(id[7..]) != null ? new(id, 0) : null;
        lock (Gate)
            return _current != null && _current.Entries.ContainsKey(id) ? new(id, _current.Created) : null;
    }

    // Only catalogue identities reach the icon reader. Inspect local shortcut
    // targets on the worker, without following a link's custom icon location.
    internal static (byte[]? Item, string? Program) IconSource(IconKey key)
    {
        if (key.Id.StartsWith("system:", StringComparison.Ordinal))
            return (null, InstalledShell.UtilityPath(key.Id[7..]));
        Entry? entry;
        lock (Gate)
            if (_current == null || key.Generation != _current.Created ||
                !_current.Entries.TryGetValue(key.Id, out entry)) return default;
        if (entry.ShellId != null) return (entry.ShellId.ToArray(), null);
        if (entry.Path == null || !Path.IsPathFullyQualified(entry.Path)) return default;
        if (!key.Id.StartsWith("lnk:", StringComparison.Ordinal)) return (null, entry.Path);
        var link = new FileInfo(entry.Path);
        if (!LocalDirectory(link.Directory) || !link.Exists || (link.Attributes & FileAttributes.ReparsePoint) != 0 ||
            InstalledShell.ShortcutProgram(link.FullName) is not string file) return default;
        var program = new FileInfo(file);
        return LocalDirectory(program.Directory) && (program.Attributes & FileAttributes.ReparsePoint) == 0
            ? (null, program.FullName) : default;
    }

    private static Entry? ShellEntry(InstalledApp app)
    {
        lock (Gate)
            return _current != null && _current.Entries.TryGetValue(app.Id, out var entry) &&
                entry.App == app && entry.ShellAllowed && InstalledShell.AllowedApp(app) ? entry : null;
    }

    internal static bool AvailableInShell(InstalledApp app) => ShellEntry(app) != null;
    internal static string? WindowKey(InstalledApp app) => ShellEntry(app)?.WindowKey;

    internal static bool Launch(InstalledApp app, bool independent = false)
    {
        Entry? entry;
        lock (Gate)
        {
            if (app?.Id == null || _current == null || !_current.Entries.TryGetValue(app.Id, out entry) ||
                entry.App != app || independent && (!entry.ShellAllowed || !InstalledShell.AllowedApp(app))) return false;
        }

        try
        {
            if (entry.ShellId != null)
            {
                var pinned = GCHandle.Alloc(entry.ShellId, GCHandleType.Pinned);
                try
                {
                    var info = new ExecuteInfo
                    {
                        Size = (uint)Marshal.SizeOf<ExecuteInfo>(), Mask = 0x0C | 0x400, // INVOKEIDLIST | FLAG_NO_UI
                        IdList = pinned.AddrOfPinnedObject(), Show = 1
                    };
                    return ShellExecuteExW(ref info);
                }
                finally { pinned.Free(); }
            }
            if (entry.Path == null) return false;
            bool shortcut = entry.App.Id.StartsWith("lnk:", StringComparison.Ordinal);
            if (shortcut)
            {
                var link = new FileInfo(entry.Path);
                if (!LocalDirectory(link.Directory) || !link.Exists ||
                    !link.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
                    (link.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    (independent && !InstalledShell.AppShortcut(link.FullName))) return false;
            }
            using var process = Process.Start(new ProcessStartInfo(entry.Path)
                { UseShellExecute = shortcut || entry.App.Id == "builtin:settings" });
            return true;
        }
        catch (Exception ex) when (Unavailable(ex)) { return false; }
    }

    private static bool Unavailable(Exception error) => error is COMException or InvalidComObjectException or
        InvalidCastException or Win32Exception or
        InvalidOperationException or IOException or ArgumentException or UnauthorizedAccessException or
        NotSupportedException or EntryPointNotFoundException or DllNotFoundException or MarshalDirectiveException;

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint context, in Guid handler, in Guid iid, out IEnumShellItems items);
        [PreserveSig] int GetParent(out IShellItem item);
        [PreserveSig] int GetDisplayName(uint type, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
    }

    [ComImport, Guid("70629033-E363-4A28-A567-0DB78006E6D7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint count, out IShellItem item, out uint fetched);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExecuteInfo
    {
        public uint Size, Mask;
        public nint Owner, Verb, File, Arguments, Directory;
        public int Show;
        public nint Instance, IdList, Class, ClassKey;
        public uint HotKey;
        public nint Icon, Process;
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderItem(in Guid folder, uint flags, nint token,
        in Guid iid, out IShellItem item);
    [DllImport("shell32.dll")] private static extern int SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object item, out nint list);
    [DllImport("shell32.dll")] private static extern uint ILGetSize(nint list);
    [DllImport("shell32.dll")] private static extern bool ShellExecuteExW(ref ExecuteInfo info);
}
