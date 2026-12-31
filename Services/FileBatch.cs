using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Daybreak;

// A window owns one journal. Each inverse refers to an exact object, never
// just a filename. Interrupted operations leave the completed steps undoable.
internal sealed partial class FileBatch
{
    private const int MaxHistory = 24;
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private sealed record Step(FileItem Item, string? MoveTo = null, string? Tree = null, RecycledItem? Bin = null,
        string? OtherDrivePath = null);
    private sealed record Entry(string Label, List<Step> Steps);
    private readonly List<Entry> _undo = [], _redo = [];
    private readonly Dictionary<string,string> _relocations = new(Paths);
    private readonly HashSet<string> _recycledFolders = new(Paths);
    internal IReadOnlySet<string> RecycledFolders => _recycledFolders;
    internal IReadOnlyDictionary<string,string> Relocations => _relocations;
    internal bool CanUndo => _undo.Count != 0;
    internal bool CanRedo => _redo.Count != 0;
    internal string UndoLabel => CanUndo ? _undo[^1].Label : "";
    internal string RedoLabel => CanRedo ? _redo[^1].Label : "";
    internal int NetworkSkipped {get;private set;}

    internal string[] HistoryPreview(bool redo)
    {
        var history = redo ? _redo : _undo;
        return history.Count == 0 ? [] : history[^1].Steps.AsEnumerable().Reverse().Select(step =>
            step.Bin != null ? $"Restore   →   {step.Bin.Path}" :
            step.MoveTo != null ? $"{step.Item.Path}   →   {step.MoveTo}" :
            $"Recycle   ·   {step.Item.Path}").ToArray();
    }

    internal static string[] RenameSeries(IReadOnlyList<FileItem> items, string stem, int start = 1)
    {
        if (string.IsNullOrWhiteSpace(stem) || start < 0 || start > int.MaxValue - items.Count)
            throw new ArgumentException("Enter a name and a valid starting number.");
        if (items.Count == 1) return [stem];
        return items.Select((item, index) =>
            $"{stem} ({start + index})" + (item.IsFolder ? "" : Path.GetExtension(item.Name))).ToArray();
    }

    internal string[] CreateFolder(string directory, string name, CancellationToken token = default,
        IProgress<string>? progress = null)
    {
        _relocations.Clear();
        token.ThrowIfCancellationRequested();
        string path = FileOperations.CreateFolder(directory, name);
        Register("New folder", [Pick(path)], default);
        return [path];
    }

    internal string[] RegisterCreated(IReadOnlyList<string> paths, CancellationToken token = default,
        IProgress<string>? progress = null) => RegisterCreated(paths.Select(Pick).ToArray(), token, progress);

    internal string[] RegisterCreated(IReadOnlyList<FileItem> items, CancellationToken token = default,
        IProgress<string>? progress = null)
    {
        _relocations.Clear();
        return Register("Archive", items, token);
    }

    private string[] Register(string label, IReadOnlyList<FileItem> items, CancellationToken token)
    {
        ValidateSelection(items, token);
        var steps = items.Select(item => new Step(item, Tree: Signature(item, token))).ToList();
        Remember(label, steps);
        return items.Select(i => i.Path).ToArray();
    }

    internal string[] Rename(IReadOnlyList<FileItem> items, IReadOnlyList<string> names,
        CancellationToken token = default, IProgress<string>? progress = null)
    {
        _relocations.Clear();
        if (items.Count != names.Count) throw new ArgumentException("Each item needs a new name.");
        items = RefreshFolders(items);
        ValidateSelection(items, token);
        var targets = items.Select((item, i) => FileOperations.Child(Parent(item), names[i])).ToArray();
        CheckTargets(items, targets, rename: true);
        var steps = new List<Step>();
        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var item = items[i];
                if (item.Path == targets[i]) continue;
                progress?.Report($"Renaming {i + 1:N0} of {items.Count:N0}");
                steps.Add(Relocate(item, targets[i]));
            }
            return targets;
        }
        finally { Remember("Rename", steps); }
    }

    internal string[] Transfer(IReadOnlyList<FileItem> items, string destination, bool move,
        CancellationToken token = default, IProgress<string>? progress = null,string[]? reviewed=null,bool project=false)
    {
        _relocations.Clear();
        NetworkSkipped=0;
        token.ThrowIfCancellationRequested();
        if (items.Count == 0) throw new ArgumentException("Select at least one item.");
        if (FileShares.IsShare(destination) || items.Any(i => FileShares.IsShare(i.Path)))
        {
            string[] results = FileShares.Transfer(items,destination,move,token,progress,out int skipped,out var kept,reviewed,project);
            NetworkSkipped=skipped;
            if(move)
                for(int i=0;i<items.Count;i++)
                    if(items[i].IsFolder && !kept.Contains(items[i].Path))_relocations[items[i].Path]=results[i];
            if (FileShares.IsShare(destination)) _redo.Clear();
            else Register("Copy", results.Select(Pick).ToArray(), default);
            return results;
        }
        destination = FileBrowser.Normalize(destination);
        using var pins = new FileOperations.DirectoryPins();
        pins.Add(destination);
        items = RefreshFolders(items);
        ValidateSelection(items, token);
        var targets = move ? FileShares.MoveTargets(items,destination,token,reviewed) :
            items.Select(item => FileOperations.Child(destination, item.Name)).ToArray();
        CheckTargets(items, targets, rename: false);
        if (move && items.Any(i => i.Path[0] != destination[0]) &&
            (items.Any(i => i.LegacyId) || LocalFileId.FatVolume(new DriveInfo(destination[..3]).DriveFormat)))
            throw new IOException("Use Copy between drives when one is FAT or exFAT. A cross-drive move requires recoverable originals.");
        var steps = new List<Step>();
        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var item = items[i];
                string target = targets[i];
                progress?.Report($"{(move ? "Moving" : "Copying")} {i + 1:N0} of {items.Count:N0}");
                if (move && target[0] == item.Path[0])
                {
                    steps.Add(Relocate(item, target));
                    continue;
                }
                if (move) FileRecycle.CheckDrive(item.Path);
                CopyTree(item, target, move, steps, token, progress);
                if (move && item.IsFolder) _relocations[item.Path] = target;
            }
            return targets;
        }
        finally { Remember(move ? "Move" : "Copy", steps); }
    }

    internal string[] Delete(IReadOnlyList<FileItem> items, CancellationToken token = default,
        IProgress<string>? progress = null)
    {
        _recycledFolders.Clear();
        _relocations.Clear();
        items = RefreshFolders(items);
        ValidateSelection(items, token);
        foreach (var item in items) FileRecycle.CheckDrive(item.Path);
        var steps = new List<Step>();
        try
        {
            foreach (var item in items)
            {
                token.ThrowIfCancellationRequested();
                progress?.Report($"Recycling {steps.Count + 1:N0} of {items.Count:N0}");
                string? contents = Signature(item, token);
                steps.Add(new(item, Tree: contents, Bin: FileRecycle.Send(item, token)));
                if (item.IsFolder) _recycledFolders.Add(item.Path);
            }
            return [];
        }
        finally { Remember("Recycle", steps); }
    }

    internal string[] Restore(IReadOnlyList<RecycledItem> items, CancellationToken token = default,
        IProgress<string>? progress = null)
    {
        _relocations.Clear();
        if (items.Count == 0 || items.Select(i => i.Path).Distinct(Paths).Count() != items.Count)
            throw new IOException("Choose items with distinct original paths.");
        foreach (var row in items) { token.ThrowIfCancellationRequested(); FileRecycle.Verify(row); }
        var steps = new List<Step>();
        try
        {
            foreach (var row in items)
            {
                token.ThrowIfCancellationRequested();
                progress?.Report($"Restoring {steps.Count + 1:N0} of {items.Count:N0}");
                string? contents = Signature(row.Stored, token);
                var restored = FileRecycle.Restore(row);
                steps.Add(new(restored, Tree: contents));
            }
            return steps.Select(s => s.Item.Path).ToArray();
        }
        finally { Remember("Restore", steps); }
    }

    internal string[] Undo(CancellationToken token = default, IProgress<string>? progress = null) =>
        Replay(_undo, _redo, token, progress);

    internal string[] Redo(CancellationToken token = default, IProgress<string>? progress = null) =>
        Replay(_redo, _undo, token, progress);

    internal void CheckUndo(CancellationToken token = default)
    {
        if (CanUndo) CheckReplay(_undo[^1], token);
    }

    private static void CheckReplay(Entry entry, CancellationToken token)
    {
        foreach (var step in entry.Steps)
        {
            token.ThrowIfCancellationRequested();
            if (step.Bin is { } saved) FileRecycle.Verify(saved);
            else if (step.MoveTo != null)
            {
                CheckCurrent(step.Item);
                if (!Paths.Equals(step.Item.Path, step.MoveTo)) Empty(step.MoveTo);
            }
            else CheckSignature(step, token);
        }
    }

    private string[] Replay(List<Entry> from, List<Entry> to, CancellationToken token, IProgress<string>? progress)
    {
        _recycledFolders.Clear();
        _relocations.Clear();
        if (from.Count == 0) return [];
        var entry = from[^1];
        CheckReplay(entry, token);
        int count = entry.Steps.Count;
        var reverse = new List<Step>();
        try
        {
            while (entry.Steps.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var step = entry.Steps[^1];
                progress?.Report($"{entry.Label} · {reverse.Count + 1:N0} of {count:N0}");
                if (step.Bin is { } saved)
                {
                    var restored = FileRecycle.Restore(saved);
                    reverse.Add(step with { Item = restored, Bin = null });
                }
                else if (step.MoveTo != null) reverse.Add(Relocate(step.Item, step.MoveTo));
                else
                {
                    var current = CheckSignature(step, token);
                    reverse.Add(step with { Item = current, Bin = FileRecycle.Send(current, token) });
                    if (current.IsFolder && step.OtherDrivePath != null)
                        _relocations[current.Path] = step.OtherDrivePath;
                    else if (current.IsFolder) _recycledFolders.Add(current.Path);
                }
                entry.Steps.RemoveAt(entry.Steps.Count - 1);
            }
        }
        finally
        {
            if (entry.Steps.Count == 0) from.RemoveAt(from.Count - 1);
            if (reverse.Count > 0) to.Add(new(entry.Label, reverse));
        }
        return reverse.Where(step => step.Bin == null).Select(step => step.Item.Path).ToArray();
    }

    private void Remember(string label, List<Step> steps)
    {
        if (steps.Count == 0) return;
        _redo.Clear();
        // Recycling can change a FAT item's ID. Do not offer a destructive
        // inverse when we could not verify a subsequent restore.
        if (steps.Any(s => s.Item.LegacyId && s.MoveTo == null)) return;
        if (_undo.Count == MaxHistory) _undo.RemoveAt(0);
        _undo.Add(new(label, steps));
    }

    private Step Relocate(FileItem item, string target)
    {
        string destination = Path.GetDirectoryName(target)!;
        var moved = FileOperations.Relocate(item, destination, Path.GetFileName(target));
        if (moved.IsFolder) _relocations[item.Path] = moved.Path;
        return new(moved, item.Path);
    }

    private static string Parent(FileItem item) => Path.GetDirectoryName(item.Path)!;

    // NTFS can cache a directory's old write time in its parent's index.
    // Refresh only that field, retaining the identity the user selected.
    private static FileItem RefreshFolder(FileItem item) =>
        !item.IsFolder || FileShares.IsShare(item.Path) ? item :
            item with { ModifiedUtc = FileOperations.Pick(item.Path).ModifiedUtc };

    private static FileItem[] RefreshFolders(IReadOnlyList<FileItem> items) => items.Select(RefreshFolder).ToArray();

    private static void CheckTargets(IReadOnlyList<FileItem> items, string[] paths, bool rename)
    {
        if (paths.Distinct(Paths).Count() != paths.Length) throw new IOException("Two items would have the same name.");
        for (int i = 0; i < paths.Length; i++)
        {
            string source = items[i].Path, target = paths[i];
            if (items[i].IsFolder && target.StartsWith(source + "\\", StringComparison.OrdinalIgnoreCase))
                throw new IOException("A folder cannot be transferred into itself.");
            if (!rename || !Paths.Equals(target, source)) Empty(target);
        }
    }

    internal static void Empty(string target)
    {
        try { _ = File.GetAttributes(target); }
        catch (FileNotFoundException) { return; }
        throw new IOException($"“{Path.GetFileName(target)}” already exists. No existing item was replaced.");
    }

    private static void CheckCurrent(FileItem item)
    {
        if (FileShares.IsShare(item.Path) || !FileBrowser.IsCurrent(item))
            throw new InvalidOperationException("An item changed or is unavailable. Refresh and select it again.");
    }

    private static void ValidateSelection(IReadOnlyList<FileItem> items, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (items.Count == 0) throw new ArgumentException("Select at least one item.");
        var paths = new HashSet<string>(Paths);
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            CheckCurrent(item);
            if (!paths.Add(item.Path)) throw new IOException("The same item was selected twice.");
        }
        foreach (var item in items)
            for (string? parent = Parent(item); parent != null; parent = Path.GetDirectoryName(parent))
                if (paths.Contains(parent)) throw new IOException("Select the folder or its contents, not both.");
    }
}
