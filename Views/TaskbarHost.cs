using System;
using System.Windows;
using Forms = System.Windows.Forms;

namespace Daybreak;

public partial class App
{
    // Keep ownership at app level so switching sidebar edge, pin or theme
    // does not temporarily expose the taskbar or lose the original state.
    private readonly TaskbarSession _taskbarSession = new(new WindowsTaskbar(), Profile.Folder);

    private void RecoverTaskbar()
    {
        if (!_taskbarSession.RecoveryPending) return;
        TurnOffTaskbarOption();
        string? error = _taskbarSession.Recover(() =>
            MessageBox.Show("Daybreak closed before it could restore the Windows taskbar. Restore its previous visible setting?\n\n" +
                "Choose No to keep the current Windows setting. Daybreak’s auto-hide option will stay off either way.",
                "Restore Windows taskbar", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) == MessageBoxResult.Yes);
        if (error != null) TaskbarWarning(error);
    }

    private void TurnOffTaskbarOption()
    {
        if (!_profile.AutoHideWindowsTaskbar) return;
        var next = _profile with { AutoHideWindowsTaskbar = false };
        if (!Commit(next)) _profile = next;
    }

    private void SyncWindowsTaskbar()
    {
        bool requested = _profile.CommandCentre && _profile.AutoHideWindowsTaskbar && _bar?.IsVisible == true;
        bool active = _taskbarSession.Active;
        if (!requested)
        {
            ReleaseWindowsTaskbar();
            if (active) _bar?.RefreshPlacement();
            return;
        }
        if (active) return;
        var error = _taskbarSession.Enable();
        if (error != null)
        {
            TurnOffTaskbarOption();
            TaskbarWarning(error);
        }
        _bar?.RefreshPlacement();
    }

    private void ReleaseWindowsTaskbar()
    {
        string? error = _taskbarSession.Release();
        if (error != null && !_terminating) TaskbarWarning(error);
    }

    private void CheckWindowsTaskbar()
    {
        if (!_taskbarSession.ChangedInWindows()) return;
        ReleaseWindowsTaskbar();
        TurnOffTaskbarOption();
        _bar?.RefreshPlacement();
    }

    private void TaskbarWarning(string message) =>
        _tray?.ShowBalloonTip(7500, "Windows taskbar", message, Forms.ToolTipIcon.Warning);
}
