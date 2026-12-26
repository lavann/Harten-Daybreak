using System;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class CommandBar
{
    internal nint[] ReplacementBars()
    {
        if (_closing || _taskbar is not { Reserved: true, IsVisible: true }) return [];
        return _extras.Values.Where(b => b.IsVisible && b.Reserved).Prepend(_taskbar)
            .Select(b => new WindowInteropHelper(b).Handle).ToArray();
    }

    internal void SetNativeTray(NativeTrayHost? host)
    {
        if (_deskTray == null || _deskTray.NativeIcons == host) return;
        _deskTray.Close();
        _deskTray.NativeIcons = host;
        RefreshPlacement();
    }
}

public partial class App
{
    private TaskbarGuard? _guard;
    private NativeTrayHost? _nativeTray;
    private DispatcherTimer? _health;
    private int _preferenceCheck;

    private void StartOnly()
    {
        if (_guard != null || _terminating || _bar == null) return;
        // The child exclusively owns changes to Windows while this mode is on.
        if (_taskbarSession.Release() is { } releaseError) { FallBack(releaseError); return; }
        var guard = TaskbarGuard.Start(_bar.ReplacementBars(), out var error);
        if (guard == null) { FallBack(error ?? "Taskbar protection is unavailable."); return; }
        _guard = guard;
        _nativeTray = NativeTrayHost.Start(() => guard.Releasing);
        if (_nativeTray == null)
        {
            FallBack("Daybreak couldn’t host tray icons on this desktop. Returning to Companion.");
            return;
        }
        _bar.SetNativeTray(_nativeTray);
        _health = new DispatcherTimer(TimeSpan.FromMilliseconds(750), DispatcherPriority.Normal,
            CheckOnly, Dispatcher);
        _health.Start();
        ConfigureDesktopKeys();
    }

    private void CheckOnly(object? sender, EventArgs e)
    {
        if (_guard == null || _terminating || sender != _health) return;
        _bar?.ShortcutHeartbeat();
        if (_bar is { KeysStopped: true } bar && !_guard.Releasing && _nativeTray?.Running == true)
        {
            bar.ReleaseDesktopKeys();
            TaskbarWarning("Daybreak’s keyboard shortcuts stopped. Windows shortcuts are available. Check your settings.");
        }
        if (_nativeTray?.Running == true && _bar != null && _guard.Pulse(_bar.ReplacementBars()) &&
            (++_preferenceCheck % 4 != 0 || new WindowsTaskbar().ReadAutoHide() != false)) return;
        FallBack("The Windows taskbar is back. Daybreak only was switched off.");
    }

    private string? StopOnly()
    {
        _bar?.ReleaseDesktopKeys();
        _health?.Stop();
        _health = null;
        _bar?.SetNativeTray(null);
        _nativeTray?.Dispose();
        _nativeTray = null;
        var error = _guard?.Stop();
        _guard = null;
        if (error != null && !_terminating) TaskbarWarning(error);
        return error;
    }

    private void FallBack(string reason)
    {
        var error = StopOnly();
        var safe = _profile with { DaybreakOnly = false, AutoHideWindowsTaskbar = false };
        if (!Commit(safe))
        {
            _profile = safe;
            _bar?.Update(safe, _snapshot, _readings, DateTime.Now);
        }
        if (error == null) TaskbarWarning(reason);
    }
}
