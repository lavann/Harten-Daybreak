using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Daybreak;

// A workspace and a Start project may have the same name, or even the same
// GUID. Keep their keys, journals and actions independent.
internal sealed record ProjectSource(Workspace? Layout, StartPlace? Place, WorkProfile? Linked)
{
    internal string Id => Layout?.Id ?? Place!.Id;
    internal string Name => Layout?.Name ?? Place!.Name;
    internal string Key => Layout?.Key ?? Place!.Key;
    internal string JournalRoot(string root) => Layout != null ? root : Path.Combine(root, "start-projects");
    internal string[] Agents => Layout?.AgentIds ?? (Place?.ThreadId is string id ? [id] : []);

    internal static ProjectSource[] List(WorkspaceStore workspaces, StartLibrary start, Profile profile, string? current)
    {
        if (profile.PulsePrivate) return [];
        return workspaces.Items.OrderByDescending(w => w.Id == current)
            .Select(w => new ProjectSource(w, null, workspaces.FindProfile(w.WorkProfileId)))
            .Concat(start.Places.Where(p => p.Project && p.VisibleTo(profile) && p.Valid && WorkProfile.ValidId(p.Id))
                .Select(p => new ProjectSource(null, p, null))).ToArray();
    }

    internal static Workspace? Current(WorkspaceStore store, Workspace expected)
    {
        var live = store.Items.FirstOrDefault(w => w.Id == expected.Id);
        return live != null && JsonSerializer.Serialize(live) == JsonSerializer.Serialize(expected) ? live : null;
    }

    internal string[] Directories(ProjectJournal journal)
    {
        var roots = new List<string>();
        void Add(string path)
        {
            if (ProjectJournal.TryFolder(path, out var local) && !roots.Contains(local, StringComparer.OrdinalIgnoreCase))
                roots.Add(local);
        }
        foreach (string path in journal.Folders) Add(path);
        if (Place != null) Add(Place.Folder);
        if (Layout != null)
            foreach (var item in Layout.ProjectItems)
                if (item.Kind is WorkspaceTarget.Terminal or WorkspaceTarget.Folder) Add(item.Value);
        return roots.ToArray();
    }

    // The only file action is revealing an existing entry in Explorer.
    internal static string? ResolveFile(ProjectFile file, IReadOnlyList<string> roots)
    {
        if (!roots.Contains(file.Folder, StringComparer.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(file.RelativePath) || Path.IsPathRooted(file.RelativePath) ||
            file.RelativePath.Split('\\','/').Any(p => p is "" or ".." or ".")) return null;
        string path = Path.Combine(file.Folder, file.RelativePath);
        if (!ProjectJournal.TryFolder(path, out var full) ||
            !full.StartsWith(Path.TrimEndingDirectorySeparator(file.Folder) + "\\", StringComparison.OrdinalIgnoreCase) ||
            Path.GetDirectoryName(full) is not string parent || !ProjectFolders.SafeDirectory(parent)) return null;
        var found = new FileInfo(full);
        return found.Exists && (found.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0 ? full : null;
    }
}
