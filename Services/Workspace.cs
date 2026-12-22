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
    string? ImagePath = null, string? AppUserModelId = null)
{
    // Native creation FILETIME is transient. Never persist PIDs or process times in a layout.
    internal long? ProcessStarted { get; init; }
}

internal sealed record Workspace(string Id, string Name, DateTimeOffset Saved, WorkspaceWindow[] Windows, bool Reopen = false)
{
    public string[] AgentIds { get; init; } = [];
    public string? OpenThreadId { get; init; }
    public WorkspaceTarget[] ProjectItems { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkProfileId { get; init; }
    internal string Key => "workspace:" + Id;
    internal Workspace LayoutOnly() => this with { Reopen = false, ProjectItems = [], OpenThreadId = null, WorkProfileId = null };
    internal bool Valid => Id is { Length: 36 } && Guid.TryParseExact(Id, "D", out var guid) && guid != Guid.Empty &&
        (WorkProfileId == null || WorkProfile.ValidId(WorkProfileId)) &&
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
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkProfile[]? Profiles { get; init; }
    internal WorkProfile[] AvailableProfiles => Profiles ?? WorkProfile.Defaults;

    // An explicit empty list means the user deleted all profiles. Only null supplies defaults.
    private int FormatVersion => Profiles != null || Items.Any(w => w.WorkProfileId != null) ? 3 :
        Items.Any(w => w.ProjectItems.Length > 0) ? 2 : 1;

    private static bool SameId(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal WorkProfile? FindProfile(string? id) =>
        id == null ? null : AvailableProfiles.FirstOrDefault(p => SameId(p.Id, id));

    private void Validate()
    {
        var profiles = AvailableProfiles;
        var comparer = StringComparer.OrdinalIgnoreCase;
        if (Version is < 1 or > 3 || profiles.Length > WorkProfile.Limit ||
            profiles.Any(p => p == null || !p.Valid) ||
            profiles.Select(p => p.Name.Trim()).Distinct(comparer).Count() != profiles.Length)
            throw new InvalidDataException("Invalid work profiles.");
        var ids = profiles.Select(p => p.Id).ToHashSet(comparer);
        if (ids.Count != profiles.Length || Items == null || Items.Any(w => w == null || !w.Valid ||
            (w.WorkProfileId != null && !ids.Contains(w.WorkProfileId))) ||
            Items.Select(w => w.Id).Distinct(comparer).Count() != Items.Length ||
            Items.Select(w => w.Name.Trim()).Distinct(comparer).Count() != Items.Length)
            throw new InvalidDataException("Invalid workspace library.");
    }

    internal static WorkspaceStore Load(string folder)
    {
        string path = Path.Combine(folder, FileName);
        if (!File.Exists(path)) return new();
        var store = JsonSerializer.Deserialize<WorkspaceStore>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Invalid workspace library.");
        store.Validate();
        if (store.Version != store.FormatVersion) throw new InvalidDataException("Invalid workspace version.");
        return store;
    }

    internal WorkspaceStore Put(Workspace item)
    {
        Validate();
        if (item == null || !item.Valid) throw new InvalidDataException("Check the name and selected windows.");
        if (item.WorkProfileId != null && FindProfile(item.WorkProfileId) == null)
            throw new InvalidDataException("This work profile is unavailable. Choose another profile or remove the link.");
        var existing = Items.FirstOrDefault(x => SameId(x.Id, item.Id));
        item = item with { Id = existing?.Id ?? item.Id, Name = item.Name.Trim() };
        if (Items.Any(x => !SameId(x.Id, item.Id) && x.Name.Trim().Equals(item.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("A workspace already has that name. Choose another name.");
        return this with { Items = Items.Where(x => !SameId(x.Id, item.Id)).Prepend(item).ToArray() };
    }

    internal WorkspaceStore Remove(string id) => this with { Items = Items.Where(x => !SameId(x.Id, id)).ToArray() };

    internal WorkspaceStore PutProfile(WorkProfile item)
    {
        Validate();
        if (item == null || !item.Valid) throw new InvalidDataException("Check the profile name, intervals and app rules.");
        var profiles = AvailableProfiles.ToList();
        item = item with { Name = item.Name.Trim(), BackgroundApps = item.BackgroundApps.ToArray() };
        if (profiles.Any(p => !SameId(p.Id, item.Id) && p.Name.Trim().Equals(item.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("A work profile already has that name. Choose another name.");
        int index = profiles.FindIndex(p => SameId(p.Id, item.Id));
        if (index >= 0) profiles[index] = item with { Id = profiles[index].Id };
        else if (profiles.Count == WorkProfile.Limit)
            throw new InvalidDataException($"You can save up to {WorkProfile.Limit} work profiles.");
        else profiles.Add(item);
        return WithProfiles(profiles.ToArray());
    }

    internal WorkspaceStore RemoveProfile(string id)
    {
        Validate();
        if (FindProfile(id) == null) return this;
        var unlinked = Items.Select(w => w.WorkProfileId != null && SameId(w.WorkProfileId, id)
            ? w with { WorkProfileId = null } : w).ToArray();
        return WithProfiles(AvailableProfiles.Where(p => !SameId(p.Id, id)).ToArray()) with { Items = unlinked };
    }

    private WorkspaceStore WithProfiles(WorkProfile[] profiles) =>
        this with { Profiles = WorkProfile.IsDefaultList(profiles) ? null : profiles };

    internal void Save(string folder)
    {
        Validate();
        var output = Profiles == null ? this : WithProfiles(Profiles);
        Directory.CreateDirectory(folder);
        string temp = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, output with { Version = output.FormatVersion },
                    new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(true);
            }
            File.Move(temp, Path.Combine(folder, FileName), true);
        }
        finally { File.Delete(temp); }
    }
}
