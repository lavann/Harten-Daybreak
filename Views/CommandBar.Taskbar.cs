using System;
using System.ComponentModel;
using System.Windows.Controls;

namespace Daybreak;

internal sealed partial class CommandBar
{
    private DesktopTaskbar? _taskbar;
    private int _taskbarUnread;
    private bool TaskbarHovered => _taskbar?.IsMouseOver == true;
    internal bool HasTaskbar => _taskbar?.Reserved == true;
    internal Button? TaskbarTrayAnchor { get; private set; }
    internal event Action? TaskbarFailed;

    internal void SyncTaskbar()
    {
        if (_closing || !_profile.ShowTaskbar) { ReleaseTaskbar(); return; }
        if (_taskbar != null) return;
        try
        {
            var bar = new DesktopTaskbar();
            _taskbar = bar;
            bar.Selected += ChooseApp;
            bar.Command += TaskbarCommand;
            bar.PlacementChanged += TaskbarMoved;
            bar.Failed += () => Dispatcher.InvokeAsync(() =>
            {
                if (!_closing && bar == _taskbar) FailTaskbar();
            });
            _shell.PlacementChanged += RefreshTaskbarPlacement;
            bar.SetUnread(_taskbarUnread);
            bar.UpdateApps(_profile.ShowRunningApps, _groups, _images.Get, _switchKeyRegistered, _unavailable);
            bar.Start();
            ResumeSwitching();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or ArgumentException)
        {
            FailTaskbar();
        }
    }

    private void TaskbarCommand(string command, Button? origin)
    {
        if (_closing || _taskbar == null) return;
        if (command is not ("daybreak-tray" or "notifications")) { Queue(command); return; }
        // Queue posts the command once to this dispatcher. Only that command
        // may anchor to the bottom bar. Other callers still use the sidebar.
        TaskbarTrayAnchor = origin;
        Queue(command);
        Dispatcher.InvokeAsync(() => TaskbarTrayAnchor = null);
    }

    private void TaskbarMoved()
    {
        if (_closing) return;
        _shell.RequestRefresh();
        if (_switcher != null) PositionSwitcher(_switcher);
        if (_panel != null) PositionPanel(_panel);
        _deskTray?.Reposition();
    }

    private void RefreshTaskbarPlacement() => _taskbar?.RefreshPlacement();

    internal void SetTaskbarUnread(int count)
    {
        _taskbarUnread = count;
        _taskbar?.SetUnread(count);
    }

    private void FailTaskbar()
    {
        ReleaseTaskbar();
        TaskbarFailed?.Invoke();
    }

    internal void ReleaseTaskbar()
    {
        if (_taskbar is not { } bar) return;
        _taskbar = null;
        TaskbarTrayAnchor = null;
        _shell.PlacementChanged -= RefreshTaskbarPlacement;
        bar.Command -= TaskbarCommand;
        bar.Selected -= ChooseApp;
        bar.PlacementChanged -= TaskbarMoved;
        bar.Release();
        if (_closing) return;
        if (!_shown) SuspendSwitching();
        TaskbarMoved();
    }
}
