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
        if (TaskbarGuard.RecoveryPending)
        {
            // After an abnormal exit always return in Companion. A fresh
            // opt-in is required before hiding Explorer's taskbar again.
            if (!_profile.DaybreakOnly || Commit(_profile with { DaybreakOnly = false }))
                TaskbarGuard.AcknowledgeRecovery();
            else _profile = _profile with { DaybreakOnly = false };
            TaskbarWarning("Daybreak restored Companion after an interruption. Check the Windows bar before enabling Daybreak only again.");
        }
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

    // Changing Windows must not pass through SelectProfile/ShowDesktop. Those
    // tear down widget windows and can also recreate the Daybreak appbar.
    private void SetWindowsTaskbar(bool enabled)
    {
        if (_bar?.IsVisible != true || !_profile.CommandCentre || enabled == _profile.AutoHideWindowsTaskbar) return;
        if (enabled)
        {
            var status = _taskbarSession.Status;
            if (!status.CanChange(false))
            {
                ExplainTaskbar(status.Description(false));
                return;
            }
            if (_taskbarSession.Enable() is { } error)
            {
                ExplainTaskbar(error);
                return;
            }
        }
        // Save the preference only after Windows accepted the request.
        if (!Commit(_profile with { AutoHideWindowsTaskbar = enabled }))
        {
            if (enabled) ReleaseWindowsTaskbar();
            return;
        }
        if (!enabled) ReleaseWindowsTaskbar();
        _bar?.RefreshPlacement();
    }

    private void ExplainTaskbar(string message)
    {
        if (_bar is { IsVisible: true } bar && !_terminating)
            MessageBox.Show(bar, message, "Windows taskbar", MessageBoxButton.OK, MessageBoxImage.Information);
        else TaskbarWarning(message);
    }

    private void SyncWindowsTaskbar()
    {
        if (_profile.DaybreakOnly && _profile.CommandCentre && _bar?.IsVisible == true)
        {
            StartOnly();
            return;
        }
        StopOnly();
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
            ExplainTaskbar(error);
            return;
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

    private void TaskbarWarning(string message)
    {
        if (_bar != null) _notices.Post("taskbar", "Windows taskbar", message, "settings");
        else _tray?.ShowBalloonTip(7500, "Windows taskbar", message, Forms.ToolTipIcon.Warning);
    }
}
