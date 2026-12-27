using System;

namespace Daybreak;

public partial class App
{
    private WorkspaceLibraries? _workspaceLibraries;

    // The session host passes the linked workspace ID only while its user
    // explicitly wants separate pins and widgets. A rebuilt bar still needs
    // the current controller even when this desktop did not change.
    private void ApplySessionLibrary(string? workspaceId)
    {
        if (_terminating) return;
        Guid id = _profile.CommandCentre && Desktop && Guid.TryParseExact(workspaceId, "D", out var selected)
            ? selected : Guid.Empty;
        if ((_workspaceLibraries?.Id ?? Guid.Empty) == id)
        {
            _bar?.UseWorkspacePins(_workspaceLibraries?.Pins);
            return;
        }
        WorkspaceLibraries? next = null;
        if (id != Guid.Empty)
        {
            try { next = WorkspaceLibraries.Open(Profile.Folder, id); }
            catch (Exception ex) when (WidgetCatalogue.Expected(ex))
            {
                _notices.Post("workspace-libraries", "Workspace settings unavailable",
                    "Check your workspace’s local pins and widgets. Daybreak is using the standard layout.", "sessions");
            }
        }
        if (next == null && _workspaceLibraries == null) return;
        _workspaceLibraries = next;
        _bar?.UseWorkspacePins(next?.Pins);
        WidgetBoard.UseWorkspace(next?.Gallery);
        if (Desktop) RefreshSurfaces();
    }
}
