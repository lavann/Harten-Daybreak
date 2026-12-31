using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Daybreak;

// Persist folder views only. A desktop session never records a file to open,
// a query, clipboard contents, an operation to retry or the undo journal.
internal sealed record FilesPane(string Folder, string Sort = "Name", bool Descending = false)
{
    internal bool Valid => Sort is "Name" or "Modified" or "Type" or "Size" &&
        WorkspaceTarget.TryCreate(WorkspaceTarget.Folder, Folder, null, out var path, out _) &&
        path!.Value == Folder;
}

internal sealed record FilesTab(FilesPane Left, FilesPane? Right = null, bool RightActive = false)
{
    internal bool Valid => Left is { Valid: true } && (Right?.Valid ?? !RightActive);
    internal static FilesTab? Available(FilesPane? left, FilesPane? right, bool rightActive) =>
        left == null ? right == null ? null : new(right) : new(left, right, right != null && rightActive);
}

internal sealed record FilesSession(FilesTab[] Tabs, int ActiveTab = 0, bool LargeThumbnails = false)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SmallThumbnails { get; init; }
    internal const int Limit = 16;
    internal static bool WithinBudget(int entries, int characters) =>
        entries <= FileInventory.MaxFiles && FileInventory.WithinBudget(entries, characters);
    internal bool Valid => Tabs is { Length: > 0 and <= Limit } && ActiveTab >= 0 && ActiveTab < Tabs.Length &&
        Tabs.All(t => t is { Valid: true });
    internal string StartFolder => Tabs[0].Left.Folder;

    // Read only local directories at restore time. A drive letter could have
    // become a network mapping since save. Do not use Browse, which explicitly
    // resolves such mappings for interactive navigation.
    internal sealed record ReadyPane(FilesPane View, FolderListing Listing, FileItem[] Items);
    internal sealed record ReadyTab(int Index, ReadyPane Left, ReadyPane? Right, bool RightActive);
    internal IReadOnlyList<ReadyTab> Prepare(CancellationToken token, bool? showHidden = null)
    {
        if (!Valid) throw new InvalidDataException("Check the saved Files tabs.");
        var listings = new Dictionary<string, FolderListing?>(StringComparer.Ordinal);
        var panes = new Dictionary<FilesPane, ReadyPane>();
        // Don't multiply a single large folder's memory budget by 32 panes
        // at sign-in. Repeated views of the same folder share its metadata.
        int entries = 0, characters = 0;
        ReadyPane? Read(FilesPane? view)
        {
            token.ThrowIfCancellationRequested();
            if (view == null) return null;
            if (panes.TryGetValue(view, out var existing)) return existing;
            string folder = view.Folder;
            if (!listings.TryGetValue(folder, out var listing))
            {
                try
                {
                    int room = FileInventory.MaxFiles - entries;
                    if (room > 0 && !FileShares.IsMapped(folder))
                    {
                        var result = FileBrowser.ReadBounded(folder, token, room + 1, includeHidden: showHidden == true,
                            interactive: showHidden.HasValue);
                        int length = result.Items.Sum(item => item.Path.Length);
                        if (WithinBudget(entries + result.Items.Length, characters + length))
                        {
                            listing = result;
                            entries += result.Items.Length;
                            characters += length;
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                    InvalidOperationException or System.Security.SecurityException or NotSupportedException)
                { listing = null; }
                listings[folder] = listing;
            }
            if (listing == null) return null;
            var items = FileBrowser.Filter(listing.Items, "", view.Sort, view.Descending, token);
            return panes[view] = new(view, listing, items);
        }
        var available = new List<ReadyTab>();
        // Prefer the active tab under pressure. Present in saved order.
        foreach (int i in Enumerable.Range(0, Tabs.Length).OrderBy(i => i != ActiveTab))
        {
            var tab = Tabs[i];
            var left = Read(tab.Left);
            var right = Read(tab.Right);
            if (left != null) available.Add(new(i, left, right, right != null && tab.RightActive));
            else if (right != null) available.Add(new(i, right, null, false));
        }
        return available.OrderBy(tab => tab.Index).ToArray();
    }
}
