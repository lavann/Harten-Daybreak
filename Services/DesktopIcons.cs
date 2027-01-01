using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Daybreak;

internal enum DesktopAction { Folder, Select, Document, ConfirmShortcut }

internal static partial class FileOperations
{
    // A shortcut is executable content. Keep the confirmed file and each
    // ancestor pinned through hand-off, even if the folder changes meanwhile.
    internal static void WithDesktopShortcut(FileItem row, Action<string> launch)
    {
        if (DesktopItems.ActionFor(row, false) != DesktopAction.ConfirmShortcut)
            throw new InvalidOperationException("Choose a local shortcut.");
        using var pins = new DirectoryPins();
        pins.Add(Parent(row));
        using var source = Open(row.Path, ReadData, FileShare.Read);
        Verify(source, row);
        launch(row.Path);
    }
}

internal sealed record DesktopListing(string? Personal, string? Common, FileItem[] Items, bool Truncated)
{
    internal string Path => Personal ?? Common!;
}

internal static class DesktopItems
{
    internal const int Limit = 512;
    internal static DesktopListing Read(string folder, System.Threading.CancellationToken token, string? common = null)
    {
        // A desktop can be redirected. Never resolve a network share or
        // download placeholders in the background.
        FolderListing? Local(string? path)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path) || FileShares.IsMapped(path)) return null;
            try { return FileBrowser.ReadBounded(path, token, Limit); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                NotSupportedException or InvalidOperationException or System.Security.SecurityException) { return null; }
        }
        var personal = Local(folder);
        var shared = Local(common);
        if (personal == null && shared == null) throw new IOException("No local desktop is available.");
        // Redirected identical roots are public-only for writes. Merge before
        // sorting so a same-name public item can never shadow a personal one.
        if (shared != null && string.Equals(personal?.Path, shared.Path, StringComparison.OrdinalIgnoreCase))
            personal = null;
        var merged = (personal?.Items ?? []).Concat(shared?.Items ?? [])
            .DistinctBy(item => item.Name, StringComparer.OrdinalIgnoreCase).Take(Limit + 1).ToArray();
        var rows = FileBrowser.Filter(merged.Take(Limit).ToArray(), "", "Name", false, token);
        return new(personal?.Path, shared?.Path, rows,
            merged.Length > Limit || personal?.Truncated == true || shared?.Truncated == true);
    }

    internal static DesktopAction ActionFor(FileItem row, bool shell)
    {
        if (row.IsFolder) return DesktopAction.Folder;
        if (shell || row.OnShare || row.Name.Any(c => char.IsControl(c) ||
            char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            return DesktopAction.Select;
        if (row.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) &&
            row.Size is > 0 and <= 1048576) return DesktopAction.ConfirmShortcut;
        return FileResults.CanOpen(new SearchFile("", row.Path, row.ModifiedUtc, row.Size),fromFiles:true)
            ? DesktopAction.Document : DesktopAction.Select;
    }
}

internal readonly record struct IconCell(int Column, int Row)
{
    internal int Distance(IconCell other) =>
        (Column - other.Column) * (Column - other.Column) + (Row - other.Row) * (Row - other.Row);
}

// Only the layout lives here. A saved key can never supply a path or launch
// target. The shell preview and trial pass a null settings directory.
internal sealed class DesktopIconsLayout
{
    private sealed record Saved(int Version, Dictionary<string, IconCell> Cells);
    private readonly string? _path;
    private Dictionary<string, IconCell> _cells = new();
    private bool _readOnly;

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal DesktopIconsLayout(string? settings, string device, string directory)
    {
        if (settings == null) return;
        string scope = Hash(device + "\0" + directory.ToUpperInvariant());
        _path = Path.Join(settings, "desktop-icons-" + scope[..16] + ".json");
        try
        {
            if (!File.Exists(_path)) return;
            if (!WorkspaceTarget.AvailableFolder(settings) || File.GetAttributes(_path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException();
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is < 1 or > 131072) throw new InvalidDataException();
            var saved = JsonSerializer.Deserialize<Saved>(stream);
            if (saved is not { Version: 1, Cells.Count: <= DesktopItems.Limit } ||
                saved.Cells.Any(p => p.Key.Length != 64 || !p.Key.All(char.IsAsciiHexDigitUpper) ||
                    p.Value.Column is < 0 or > 1024 || p.Value.Row is < 0 or > 1024))
                throw new InvalidDataException();
            _cells = saved.Cells;
        }
        catch (Exception ex) when (Unavailable(ex)) { _readOnly = true; }
    }

    internal bool Custom => _cells.Count != 0;

    // Reserve saved cells first. A new alphabetically earlier file must
    // never displace an icon the user arranged. Unavailable positions (e.g.
    // a smaller screen or a widget) fall back without rewriting the layout.
    internal Dictionary<string, IconCell> Arrange(IEnumerable<string> names, IReadOnlyList<IconCell> cells)
    {
        var free = cells.ToHashSet();
        var result = new Dictionary<string, IconCell>();
        var pending = new List<string>();
        foreach (var name in names)
        {
            if (_cells.TryGetValue(Hash(name), out var saved) && free.Remove(saved))
                result[name] = saved;
            else pending.Add(name);
        }
        int index = 0;
        foreach (var cell in cells)
        {
            if (index == pending.Count) break;
            if (free.Contains(cell)) result[pending[index++]] = cell;
        }
        return result;
    }

    internal bool Move(IReadOnlyDictionary<string, IconCell> current, string name, IconCell to)
    {
        if (!current.TryGetValue(name, out var source) || source == to) return true;
        // Save the occupied cells together so an empty starting slot is
        // retained. Dropping onto another icon swaps their two locations.
        return Save(current.ToDictionary(p => Hash(p.Key),
            p => p.Key == name ? to : p.Value == to ? source : p.Value));
    }

    internal bool Sort(IEnumerable<string> ordered,IReadOnlyList<IconCell> cells)=>
        Save(ordered.Zip(cells,(name,cell)=>(name,cell)).ToDictionary(p=>Hash(p.name),p=>p.cell));
    internal bool Reset() => Save(new());

    private bool Save(Dictionary<string, IconCell> cells)
    {
        _cells = cells;
        if (_readOnly) return false;
        if (_path == null) return true;
        try
        {
            string folder = Path.GetDirectoryName(_path)!;
            Directory.CreateDirectory(folder);
            if (!WorkspaceTarget.AvailableFolder(folder) ||
                File.Exists(_path) && File.GetAttributes(_path).HasFlag(FileAttributes.ReparsePoint)) return false;
            string temp = Path.Combine(folder, Path.GetRandomFileName());
            var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
            try
            {
                using (output) JsonSerializer.Serialize(output, new Saved(1, cells));
                File.Move(temp, _path, true);
            }
            finally { File.Delete(temp); }
            return true;
        }
        catch (Exception ex) when (Unavailable(ex)) { return false; }
    }

    private static bool Unavailable(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException
        or JsonException or NotSupportedException or ArgumentException or System.Security.SecurityException;
}
