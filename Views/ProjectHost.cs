using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;

namespace Daybreak;

public partial class App
{
    private ProjectCentre? _projects;

    private void ShowProjectCentre(string? id)
    {
        if (_profile.PulsePrivate)
        {
            MessageBox.Show("Project Centre is hidden in Private display.", "Harten Daybreak");
            return;
        }
        if (_projects == null)
        {
            var view = new ProjectCentre(() => new ProjectContext(_profile, _activity.Id, _work.Active,
                _allAgents, _attention), Dispatch, RestoreProject, LinkAgents);
            _projects = view;
            view.ShowFolder = ShowFiles;
            view.Closed += (_, _) => _projects = null;
            view.Show();
        }
        _projects?.BringForward(id);
    }

    private void RestoreProject(Workspace workspace)
    {
        if (_profile.PulsePrivate || _dialogOpen || _terminating || _start?.Busy == true || _work.Busy) return;
        _start?.Close();
        ToggleStart(workspaces: true, restore: workspace);
    }

    private void LinkAgents(Workspace expected)
    {
        if (_projects == null || _profile.PulsePrivate || _dialogOpen || _terminating || _start?.Busy == true) return;
        _start?.Close();
        _dialogOpen = true;
        try
        {
            var available = _allAgents.Agents.Where(a => _profile.PulseThreads.Contains(a.Id))
                .Select(a => new ThreadChoice(a.Id, a.Name, a.Updated)).ToArray();
            var picker = new WorkspaceAgentPicker(_projects, available, expected.AgentIds, expected.OpenThreadId, false);
            if (picker.ShowDialog() != true) return;
            var store = WorkspaceStore.Load(Profile.Folder);
            var live = ProjectSource.Current(store, expected) ?? throw new InvalidDataException();
            var updated = live with { AgentIds = picker.Selected, OpenThreadId = picker.OpenThreadId };
            store.Put(updated).Save(Profile.Folder);
            _focus.Updated(live.Id, updated);
            PresentAgents();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            MessageBox.Show("Couldn’t save the links. Refresh Project Centre and check the workspace again.", "Daybreak");
        }
        finally { _dialogOpen = false; _projects?.LibraryChanged(); }
    }
}
