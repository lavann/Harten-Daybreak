using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace Daybreak;

// Identity comes from the same native AppUserModelID / image key as SwitchList.
// Launch targets are chosen once at pin time. Never fall back to a different
// app, a different browser profile, a title match or a stored command line.
internal sealed record TaskbarPin(string Key, string Name, string? CatalogId = null,
    bool ChromeProfile = false, string? Executable = null, string? Fingerprint = null)
{
    private static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);

    internal bool Valid => Digest(Key) && Name is { Length: > 0 and <= 256 } &&
        !string.IsNullOrWhiteSpace(Name) && !Name.Any(char.IsControl) && Name.IndexOfAny(['/', '\\']) < 0 &&
        (Executable != null
            ? !ChromeProfile && CatalogId == null && Digest(Fingerprint) && ImagePath(Executable)
            : Fingerprint == null && (ChromeProfile ? CatalogId == null : WorkspaceWindow.CatalogKey(CatalogId)));

    private static bool ImagePath(string path) =>
        path.Length <= 1024 && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        WorkspaceTarget.TryCreate(WorkspaceTarget.Folder, path, null, out var target, out _) &&
        string.Equals(target!.Value, path, StringComparison.OrdinalIgnoreCase);

    // Only traditional Win32 apps lacking a matching AppsFolder entry need a
    // stored path. Hold the read lock across launch and recheck the file hash.
    internal static FileStream? OpenImage(string path)
    {
        if (!ImagePath(path) || Path.GetDirectoryName(path) is not string dir ||
            !WorkspaceTarget.AvailableFolder(dir) ||
            (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory |
                FileAttributes.Offline)) != 0) return null;
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
    }

    internal static string Hash(FileStream file) => Convert.ToHexString(SHA256.HashData(file));
}

internal sealed class TaskbarPins
{
    internal const int Limit = 40;
    private const int MaxBytes = 512 * 1024;
    internal const string FileName = "taskbar-pins.json";
    private readonly string _file;
    private readonly bool _readOnly;
    // Only pins persist. Unpinned groups hold a slot until their last window
    // disappears from the combined scan, even when it moves to another display.
    private readonly HashSet<string> _running = new(StringComparer.Ordinal);
    private List<string> _order = [];
    internal IReadOnlyList<TaskbarPin> Items { get; private set; } = [];

    internal TaskbarPins(string folder)
    {
        _file = Path.Combine(folder, FileName);
        try
        {
            if (!Directory.Exists(folder)) return;
            if (!WorkspaceTarget.AvailableFolder(folder)) throw new InvalidDataException();
            if (!File.Exists(_file)) return;
            var file = new FileInfo(_file);
            if (file.Length > MaxBytes || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException();
            var pins = JsonSerializer.Deserialize<TaskbarPin[]>(File.ReadAllBytes(_file));
            if (pins == null || pins.Length > Limit || pins.Any(item => item is not { Valid: true }) ||
                pins.Select(item => item.Key).Distinct(StringComparer.Ordinal).Count() != pins.Length)
                throw new InvalidDataException();
            Items = pins;
            _order.AddRange(pins.Select(pin => pin.Key));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or
            JsonException or System.Security.SecurityException)
        {
            _readOnly = true;
        }
    }

    internal static TaskbarPins ForWorkspace(string defaults, string folder)
    {
        var pins = new TaskbarPins(folder);
        if (pins._readOnly) throw new InvalidDataException();
        if (!File.Exists(pins._file))
        {
            var original = new TaskbarPins(defaults);
            if (original._readOnly || !pins.Save(original.Items.ToArray(), createOnly: true))
                throw new InvalidDataException();
            pins._order.AddRange(pins.Items.Select(pin => pin.Key));
        }
        return pins;
    }

    internal TaskbarPin? Find(string key) => Items.FirstOrDefault(p => p.Key == key);

    internal bool Add(TaskbarPin pin)
    {
        if (!pin.Valid || Items.Count >= Limit || Find(pin.Key) != null) return false;
        var order = new List<string>(_order);
        if (!order.Contains(pin.Key)) order.Add(pin.Key);
        return Commit(order, Items.Append(pin));
    }

    internal bool Remove(TaskbarPin pin)
    {
        if (!Items.Contains(pin)) return false;
        var order = new List<string>(_order);
        if (!_running.Contains(pin.Key)) order.Remove(pin.Key);
        return Commit(order, Items.Where(p => p != pin));
    }

    // Refresh the global order once. Local projections must never evict
    // another monitor's running apps or change their relative order.
    internal void Reconcile(IEnumerable<string> runningKeys)
    {
        var live = runningKeys.ToArray();
        _running.IntersectWith(live);
        _order.RemoveAll(key => !_running.Contains(key) && Find(key) == null);
        Include(live);
    }

    private void Include(IEnumerable<string> runningKeys)
    {
        foreach (string key in runningKeys)
            if (!string.IsNullOrWhiteSpace(key) && _running.Add(key) && Find(key) == null)
                _order.Add(key);
    }

    internal IEnumerable<string> Arrange(IReadOnlyList<SwitchGroup> local)
    {
        Include(local.Select(g => g.Key));
        var visible = Order(Items, local).ToHashSet(StringComparer.Ordinal);
        return _order.Where(visible.Contains).ToArray();
    }

    internal static string[]? MoveKey(IEnumerable<string> keys, string source, string target, bool after)
    {
        var order = keys.ToList();
        if (order.Any(string.IsNullOrWhiteSpace) || order.Distinct(StringComparer.Ordinal).Count() != order.Count ||
            !order.Contains(source) || !order.Contains(target)) return null;
        if (source != target)
        {
            order.Remove(source);
            order.Insert(order.IndexOf(target) + (after ? 1 : 0), source);
        }
        return order.ToArray();
    }

    internal bool Move(string source, string target, bool after)
    {
        var next = MoveKey(_order, source, target, after);
        return next != null && (_order.SequenceEqual(next) || Commit(next.ToList(), Items));
    }

    private bool Commit(List<string> order, IEnumerable<TaskbarPin> pins)
    {
        var byKey = pins.ToDictionary(pin => pin.Key, StringComparer.Ordinal);
        var next = order.Where(byKey.ContainsKey).Select(key => byKey[key]).ToArray();
        if (next.Length != byKey.Count || (!Items.SequenceEqual(next) && !Save(next))) return false;
        _order = order;
        return true;
    }

    private bool Save(TaskbarPin[] next, bool createOnly = false)
    {
        if (_readOnly) return false;
        try
        {
            string folder = Path.GetDirectoryName(_file)!;
            if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
            if (!WorkspaceTarget.AvailableFolder(folder) ||
                (File.Exists(_file) && (File.GetAttributes(_file) & FileAttributes.ReparsePoint) != 0)) return false;
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(next);
            if (data.Length > MaxBytes) return false;
            string temp = Path.Combine(folder, Path.GetRandomFileName());
            var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
            try
            {
                using (output)
                {
                    output.Write(data);
                    output.Flush(true);
                }
                File.Move(temp, _file, !createOnly);
            }
            finally { File.Delete(temp); }
            Items = next;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return false; }
    }

    // All displays share pin order. A running pinned group occupies its
    // original slot and keeps the normal switcher, window count and markers.
    internal static IEnumerable<string> Order(IReadOnlyList<TaskbarPin> pins, IReadOnlyList<SwitchGroup> local) =>
        pins.Select(p => p.Key).Concat(local.Select(g => g.Key)).Distinct(StringComparer.Ordinal);
}

// A workspace name can be edited and is never used as a directory. Only
// an explicit link to a known workspace can select its independent copies.
internal sealed record WorkspaceLibraries(Guid Id, TaskbarPins Pins, WidgetCatalogue Gallery)
{
    internal static WorkspaceLibraries Open(string root, Guid id)
    {
        if (id == Guid.Empty || !WorkspaceTarget.AvailableFolder(root)) throw new InvalidDataException();
        string folder = Path.Combine(root, $"workspace-{id:N}");
        if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
        if (!WorkspaceTarget.AvailableFolder(folder)) throw new InvalidDataException();
        return new(id, TaskbarPins.ForWorkspace(root, folder), WidgetCatalogue.ForWorkspace(root, folder));
    }
}
