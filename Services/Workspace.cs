using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Daybreak;

internal readonly record struct WorkspaceBounds(int Left, int Top, int Width, int Height)
{
    [JsonIgnore] public int Right => Left + Width;
    [JsonIgnore] public int Bottom => Top + Height;
    internal bool Valid => Left is >= -1000000 and <= 1000000 && Top is >= -1000000 and <= 1000000 &&
        Width is > 0 and <= 100000 && Height is > 0 and <= 100000;
}

internal sealed record WorkspaceScreen(string Device, WorkspaceBounds Area, bool Primary);

// Persist only window geometry, an app label and opaque matching keys. LiveWindow
// is never passed to the serialiser and names of open documents stay transient.
internal sealed record WorkspaceWindow(string AppKey, string App, string SessionKey, string CaptionKey,
    string Device, WorkspaceBounds Area, WorkspaceBounds Bounds, string State, string? CatalogId = null)
{
    internal static bool CatalogKey(string? key) => key is { Length: 68 } &&
        key.StartsWith("app:", StringComparison.Ordinal) && key.Skip(4).All(char.IsAsciiHexDigit);

    internal bool Valid => !string.IsNullOrWhiteSpace(AppKey) && AppKey.Length <= 256 &&
        !string.IsNullOrWhiteSpace(App) && App.Length <= 256 && SessionKey is { Length: <= 256 } &&
        CaptionKey is { Length: <= 256 } && Device is { Length: > 0 and <= 256 } &&
        Area.Valid && Bounds.Valid && State is "Normal" or "Maximized" or "Minimized" &&
        (CatalogId == null || CatalogKey(CatalogId));
}

internal sealed record LiveWindow(nint Handle, uint ProcessId, string Title, WorkspaceWindow Info,
    string? ImagePath = null, string? AppUserModelId = null);

internal sealed record Workspace(string Id, string Name, DateTimeOffset Saved, WorkspaceWindow[] Windows, bool Reopen = false)
{
    public string[] AgentIds { get; init; } = [];
    public string? OpenThreadId { get; init; }
    public WorkspaceTarget[] ProjectItems { get; init; } = [];
    internal string Key => "workspace:" + Id;
    internal Workspace LayoutOnly() => this with { Reopen = false, ProjectItems = [], OpenThreadId = null };
    internal bool Valid => Guid.TryParseExact(Id, "D", out var guid) && guid != Guid.Empty &&
        !string.IsNullOrWhiteSpace(Name) && Name.Length <= 80 && !Name.Any(char.IsControl) &&
        Saved != default && Windows is { Length: <= 256 } && Windows.All(x => x is { Valid: true }) &&
        WorkspaceTarget.ValidSet(ProjectItems) && (Windows.Length > 0 || ProjectItems.Length > 0) &&
        AgentIds is { Length: <= 100 } && AgentIds.All(AgentProviders.ValidId) &&
        AgentIds.Distinct(StringComparer.Ordinal).Count() == AgentIds.Length &&
        (OpenThreadId == null || (AgentEntry.ConversationUrl(OpenThreadId) != null && AgentIds.Contains(OpenThreadId)));

    internal string Description(bool privacy)
    {
        int displays = Windows.Select(x => x.Device).Distinct().Count();
        string detail = Windows.Length == 0 ? "Project" :
            $"{Windows.Length} window{(Windows.Length == 1 ? "" : "s")} · {displays} display{(displays == 1 ? "" : "s")}";
        if (ProjectItems.Length > 0 && !privacy)
            detail += $" · {ProjectItems.Length} project item{(ProjectItems.Length == 1 ? "" : "s")}";
        if (AgentIds.Length > 0) detail += $" · {AgentIds.Length} agent{(AgentIds.Length == 1 ? "" : "s")}";
        if (OpenThreadId != null && !privacy) detail += " · Open Codex";
        if (Reopen && Windows.Length > 0) detail += " · Reopen apps";
        if (Windows.Length == 0 && privacy) return "Project · Private display";
        return privacy || Windows.Length == 0 ? detail : detail + " · " + string.Join(", ", Windows.Select(x => x.App).Distinct());
    }
}

internal sealed record WorkspaceStore
{
    internal const string FileName = "workspaces.json";
    public int Version { get; init; } = 1;
    public Workspace[] Items { get; init; } = [];

    // Older readers reject unknown versions before editing the library. Keep
    // a layout-only library compatible, including after removing the last item.
    private int FormatVersion => Items.Any(w => w.ProjectItems.Length > 0) ? 2 : 1;

    internal static WorkspaceStore Load(string folder)
    {
        string path = Path.Combine(folder, FileName);
        if (!File.Exists(path)) return new();
        var store = JsonSerializer.Deserialize<WorkspaceStore>(File.ReadAllText(path));
        if (store == null || store.Items == null || store.Items.Any(x => x == null || !x.Valid) ||
            store.Version != store.FormatVersion ||
            store.Items.Select(x => x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != store.Items.Length ||
            store.Items.Select(x => x.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != store.Items.Length)
            throw new InvalidDataException("Invalid workspace library.");
        return store;
    }

    internal WorkspaceStore Put(Workspace item)
    {
        item = item with { Name = item.Name.Trim() };
        if (!item.Valid) throw new InvalidDataException("Check the name and selected windows.");
        if (Items.Any(x => x.Id != item.Id && x.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("A workspace already has that name. Choose another name.");
        return this with { Items = Items.Where(x => x.Id != item.Id).Prepend(item).ToArray() };
    }

    internal WorkspaceStore Remove(string id) => this with { Items = Items.Where(x => x.Id != id).ToArray() };

    internal void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        string temp = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, this with { Version = FormatVersion },
                    new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(true);
            }
            File.Move(temp, Path.Combine(folder, FileName), true);
        }
        finally { File.Delete(temp); }
    }
}
