using System;
using System.Linq;
using System.Windows;

namespace Daybreak;

// The compact view uses the same Launcher and restore path as Start. This keeps
// the sidebar open while project review or profile confirmation owns focus.
internal partial class Launcher
{
    private WorkSwitcher? _workSwitcher;
    internal bool SwitchingWork => _workSwitcher != null;

    internal void EnableWorkSwitcher()
    {
        Title = "Workspaces and profiles · Harten Daybreak";
        _workSwitcher = new WorkSwitcher
        {
            Dismiss = () => { if (!_busy) Close(); },
            Manage = () => { if (!_busy) Dispatch("open-workspaces"); },
            Projects = () => { if (!_busy) Dispatch("project-centre"); },
            Restore = id =>
            {
                if (_busy || _closed || _profile.PulsePrivate || _workspaceError != null) return;
                if (_workspaces.Items.FirstOrDefault(w => w.Id == id) is { } workspace)
                    RestoreWorkspace(workspace);
            },
            Undo = () =>
            {
                if (!_busy && !_closed && !_profile.PulsePrivate && WorkspaceRestore.CanUndo)
                    RestoreWorkspace(null);
            },
            ApplyProfile = id =>
            {
                if (_profile.PulsePrivate || _workspaceError != null) return;
                if (_workspaces.FindProfile(id) is { } profile) SwitchProfile(profile);
            },
            Reset = () => SwitchProfile(null)
        };
        Content = _workSwitcher;
    }

    private void RefreshWorkSwitcher()
    {
        _workSwitcher?.Update(_workspaces, Activity.Id, Work.Active, WorkspaceRestore.CanUndo,
            _profile.PulsePrivate, _workspaceError != null);
    }

    private async void SwitchProfile(WorkProfile? profile)
    {
        if (_closed || _busy || Work.Busy || _workSwitcher == null) return;
        _busy = true;
        _workSwitcher.SetBusy(true);
        try
        {
            if (profile != null && !WorkProfilesWindow.ConfirmPriorities(this, profile, link: false)) return;
            if (_closed) return;
            var message = await Work.SetAsync(profile);
            if (_closed) return;
            RefreshWorkSwitcher();
            _workSwitcher.Notice(message, Work.Pending != 0);
            WorkspaceRestore.Report(message);
        }
        finally
        {
            _busy = false;
            if (!_closed)
            {
                _workSwitcher.SetBusy(false);
                _workSwitcher.FocusProfile(profile?.Id);
            }
        }
    }
}
