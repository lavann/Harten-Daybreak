using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class CommandBar
{
    private DesktopTaskbar? _taskbar;
    private readonly Dictionary<string, DesktopTaskbar> _extras = new(StringComparer.OrdinalIgnoreCase);
    private DispatcherTimer? _displayRefresh;
    private string? _trayDevice, _primaryDevice;
    private bool _extraWarning;
    private int _taskbarUnread;
    private bool TaskbarHovered => _taskbar?.IsMouseOver == true || _extras.Values.Any(bar => bar.IsMouseOver);
    internal bool HasTaskbar => _taskbar?.Reserved == true;
    internal BarItem? TaskbarTrayAnchor { get; private set; }
    internal Action<string?>? ArrangeRequested { get; set; }
    internal Action<DesktopTaskbar>? TaskbarStartRequested { get; set; }
    internal Func<FilesWindow?>? CurrentFiles { get; set; }
    internal Func<DiskWindow?>? CurrentDisk { get; set; }
    internal DesktopTaskbar? DefaultStartTaskbar => CodexMode ? _taskbar : null;
    internal event Action? TaskbarFailed;
    internal event Action? ExtraTaskbarFailed;

    internal void ApplyTaskbarStyle()
    {
        _taskbar?.ApplyTaskbarStyle();
        foreach (var bar in _extras.Values) bar.ApplyTaskbarStyle();
    }

    private bool TaskbarInUse() => _deskTray?.Visible == true || _switcher != null || _arrange?.Panel != null;

    internal void SyncTaskbar()
    {
        if (_closing || !_profile.ShowTaskbar) { ReleaseTaskbar(); return; }
        if (_taskbar != null) { SyncExtras(); return; }
        try
        {
            var bar = new DesktopTaskbar { IsDaybreakOnly = () => _profile.DaybreakOnly, HoldOpen = TaskbarInUse };
            _taskbar = bar;
            SetupPreviews(bar);
            bar.Selected += ChoosePrimaryApp;
            bar.Command += TaskbarCommand;
            bar.PlacementChanged += TaskbarMoved;
            bar.VisualPositionChanged += FollowNativeBar;
            bar.IsVisibleChanged += TaskbarVisibilityChanged;
            bar.Failed += () => Dispatcher.InvokeAsync(() =>
            {
                if (!_closing && bar == _taskbar) FailTaskbar();
            });
            _shell.PlacementChanged += RefreshTaskbarPlacement;
            bar.SetUnread(_taskbarUnread);
            if (_deskTray?.Current is { } status) bar.SetSystemStatus(status.AudioLabel, status.Network, status.Battery);
            bar.UpdateApps(_profile.ShowRunningApps, _groups, _images.Get, _switchKeyRegistered, _unavailable, ActivePins);
            bar.Start();
            SyncRail();
            SyncExtras();
            ResumeSwitching();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or ArgumentException)
        {
            FailTaskbar();
        }
    }

    private void TaskbarCommand(string command, BarItem? origin)
    {
        if (_closing || _taskbar == null) return;
        var source = origin?.Parent is {} parent ? Window.GetWindow(parent) as DesktopTaskbar : null;
        if (source?.Device is string device && _extras.GetValueOrDefault(device) != source) return;
        if(command=="disk-usage" && source!=null && IsEnabled)
        {
            if(CurrentDisk?.Invoke() is {IsEnabled:true} disk)
            {
                if(disk.WindowState!=WindowState.Minimized &&
                    source.ClickForeground==new System.Windows.Interop.WindowInteropHelper(disk).Handle)
                    disk.WindowState=WindowState.Minimized;
                else disk.BringForward();
            }
            return;
        }
        if (command == "daybreak-files" && source != null && IsEnabled &&
            CurrentFiles?.Invoke() is { IsVisible: true, IsEnabled: true } files)
        {
            if (files.WindowState == WindowState.Minimized)
            {
                SystemCommands.RestoreWindow(files);
                return;
            }
            if (source.ClickForeground == new System.Windows.Interop.WindowInteropHelper(files).Handle)
            {
                files.WindowState = WindowState.Minimized;
                return;
            }
        }
        if (command == "search" && source != null)
        {
            // Carry this particular click across the dispatcher hop. Two
            // taskbars can queue commands before either callback has run.
            Dispatcher.InvokeAsync(() =>
            {
                if (_closing || !IsEnabled || !source.IsVisible || !source.Reserved ||
                    (source.Device == null ? source != _taskbar : _extras.GetValueOrDefault(source.Device) != source)) return;
                ClosePanel();
                TaskbarStartRequested?.Invoke(source);
            });
            return;
        }
        if (command == "arrange" && ArrangeRequested is { } arrange)
        {
            if (IsEnabled) arrange(source?.Device ?? _primaryDevice);
            return;
        }
        if (command is not ("daybreak-tray" or "notifications")) { Queue(command); return; }
        // Queue posts the command once to this dispatcher. Only that command
        // may anchor to the bottom bar. Other callers still use the sidebar.
        TaskbarTrayAnchor = origin;
        _trayDevice = source?.Device;
        Queue(command);
        Dispatcher.InvokeAsync(() =>
        {
            TaskbarTrayAnchor = null;
            if (_trayDevice != null) _deskTray?.Reposition();
        });
    }

    private void ResetTrayDevice() => _trayDevice = null;

    private void TaskbarVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_closing || sender != _taskbar) return;
        _shell.RequestRefresh();
        SyncRail();
    }

    // Native auto-hide temporarily overlays the work area. Keep our tray
    // clear of the raised bar without making another appbar reservation.
    private void FollowNativeBar()
    {
        if (_closing) return;
        _shell.FollowCorner();
        if (_trayDevice == null) _deskTray?.Reposition();
    }

    private Rect? SecondaryTrayArea()
    {
        if (_trayDevice == null || !_extras.TryGetValue(_trayDevice, out var bar)) return null;
        // Initial WPF coordinates use the owner's DPI. Once it has an HWND
        // use the flyout's actual scale, including after a display change.
        try { return bar.TrayArea(_deskTray?.Panel is { IsLoaded: true } panel ? panel : this); }
        catch (InvalidOperationException) { return null; }
    }

    private void TaskbarMoved()
    {
        if (_closing) return;
        _shell.RequestRefresh();
        if (_switcher != null) PositionSwitcher(_switcher);
        if (_panel != null) PositionPanel(_panel);
        _deskTray?.Reposition();
    }

    private void RefreshTaskbarPlacement()
    {
        _taskbar?.RefreshPlacement();
        foreach (var bar in _extras.Values) bar.RefreshPlacement();
    }

    internal void SetTaskbarClock(DateTime now)
    {
        var disk=CurrentDisk?.Invoke();
        _taskbar?.SetDisk(disk);
        _taskbar?.SetClock(now);
        _taskbar?.Surface.UpdateQuota(_profile.ShowCodexQuota);
        foreach (var bar in _extras.Values)
        {
            bar.SetDisk(disk);
            bar.SetClock(now);
            bar.Surface.UpdateQuota(_profile.ShowCodexQuota);
        }
    }

    private void SetTaskbarStatus(string audio, string network, string power)
    {
        _taskbar?.SetSystemStatus(audio, network, power);
        foreach (var bar in _extras.Values) bar.SetSystemStatus(audio, network, power);
    }

    internal void SetTaskbarUnread(int count)
    {
        _taskbarUnread = count;
        _taskbar?.SetUnread(count);
        foreach (var bar in _extras.Values) bar.SetUnread(count);
    }

    // Listen to the sidebar's display notifications even when no secondary
    // is attached. A work-area change from our own SETPOS is not a hotplug.
    private void SyncExtras()
    {
        if (!_profile.ExtraTaskbars || !HasTaskbar || _closing)
        {
            if (_displayRefresh != null) { StopExtras(); PresentRunningApps(); }
            return;
        }
        if (_displayRefresh == null)
        {
            _displayRefresh = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
                { Interval = TimeSpan.FromMilliseconds(240) };
            _displayRefresh.Tick += (_, _) => SyncExtras();
            _shell.DisplaysChanged += QueueDisplayRefresh;
        }
        _displayRefresh.Stop();
        _extraWarning = false;
        var screens = WorkspaceWindows.Displays().Where(s => s.Area.Valid && s.Device.Length > 0).ToArray();
        _primaryDevice = screens.FirstOrDefault(s => s.Primary)?.Device;
        var devices = screens.Where(s => !s.Primary).Select(s => s.Device)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (_primaryDevice == null || screens.Length != devices.Count + 1 || devices.Contains(_primaryDevice))
        {
            devices.Clear();
            WarnExtra();
        }
        foreach (string old in _extras.Keys.Where(d => !devices.Contains(d)).ToArray()) DropExtra(old);
        foreach (string device in devices)
        {
            if (_extras.TryGetValue(device, out var existing)) { existing.RefreshPlacement(); continue; }
            try
            {
                var extra = new DesktopTaskbar(device) { HoldOpen = TaskbarInUse };
                SetupPreviews(extra);
                _extras.Add(device, extra);
                extra.Selected += group => ChooseApp(group, device, extra.ClickForeground);
                extra.Command += TaskbarCommand;
                extra.PlacementChanged += () => { if (_trayDevice == device) _deskTray?.Reposition(); };
                extra.Failed += () => Dispatcher.InvokeAsync(() =>
                {
                    if (_closing || _extras.GetValueOrDefault(device) != extra) return;
                    DropExtra(device);
                    PresentRunningApps();
                    if (WorkspaceWindows.Displays().Any(s => !s.Primary &&
                        string.Equals(s.Device, device, StringComparison.OrdinalIgnoreCase))) WarnExtra();
                });
                extra.SetUnread(_taskbarUnread);
                if (_deskTray?.Current is { } status) extra.SetSystemStatus(status.AudioLabel, status.Network, status.Battery);
                extra.Start();
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or ArgumentException)
            {
                DropExtra(device);
                WarnExtra();
            }
        }
        PresentRunningApps();
    }

    private void QueueDisplayRefresh()
    {
        if (_closing || _displayRefresh == null) return;
        _displayRefresh.Stop();
        _displayRefresh.Start();
    }

    private void WarnExtra()
    {
        if (_extraWarning) return;
        _extraWarning = true;
        ExtraTaskbarFailed?.Invoke();
    }

    private void DropExtra(string device)
    {
        if (!_extras.Remove(device, out var bar)) return;
        if (_trayDevice == device) { ResetTrayDevice(); _deskTray?.Close(); }
        if (_switcherDevice == device) _switcher?.Close();
        bar.Command -= TaskbarCommand;
        bar.Release();
    }

    private void StopExtras()
    {
        _shell.DisplaysChanged -= QueueDisplayRefresh;
        _displayRefresh?.Stop();
        _displayRefresh = null;
        _primaryDevice = null;
        foreach (string device in _extras.Keys.ToArray()) DropExtra(device);
    }

    private void FailTaskbar()
    {
        ReleaseTaskbar();
        TaskbarFailed?.Invoke();
    }

    internal void ReleaseTaskbar()
    {
        if (_taskbar is not { } bar) return;
        StopExtras();
        _taskbar = null;
        TaskbarTrayAnchor = null;
        _shell.PlacementChanged -= RefreshTaskbarPlacement;
        bar.Command -= TaskbarCommand;
        bar.Selected -= ChoosePrimaryApp;
        bar.PlacementChanged -= TaskbarMoved;
        bar.VisualPositionChanged -= FollowNativeBar;
        bar.IsVisibleChanged -= TaskbarVisibilityChanged;
        bar.Release();
        if (_closing) return;
        SyncRail();
        if (!_shown) SuspendSwitching();
        TaskbarMoved();
    }
}
