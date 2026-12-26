using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class CommandBar
{
    private const int SwitchKey = 0x4444;
    private readonly DispatcherTimer _appTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(400)
    };
    private WindowSwitcher? _switcher;
    private IReadOnlyList<SwitchGroup> _groups = [];
    private IReadOnlyList<SwitchGroup> _hiddenOrder = [];
    private SwitchIcons _images = new();
    private bool _switchKeyRegistered, _capturing, _activating, _unavailable;
    private nint _lastExternal;
    private long _lastScan;
    private int _generation;
    private bool ShowAppLists => _shown || HasTaskbar;

    private void PresentRunningApps()
    {
        _strip.Apps.Update(_groups, _images.Get, Right, _switchKeyRegistered, _unavailable);
        _taskbar?.UpdateApps(_profile.ShowRunningApps, _groups, _images.Get, _switchKeyRegistered, _unavailable);
    }

    private void ConfigureSwitching()
    {
        StopSwitching();
        if (!_profile.ShowRunningApps || _closing || _source == null) return;
        _switchKeyRegistered = _profile.WindowShortcut && RegisterHotKey(_source.Handle, SwitchKey, 0x4003, 0x57);
        PresentRunningApps();
        _appTimer.Tick += CheckWindows;
        if (ShowAppLists) ResumeSwitching();
    }

    private void ResumeSwitching()
    {
        if (!_profile.ShowRunningApps || _closing || _appTimer.IsEnabled) return;
        _appTimer.Start();
        RefreshRunningApps();
    }

    private void SuspendSwitching()
    {
        if (HasTaskbar) return;
        _appTimer.Stop();
        _generation++;
        // Preserve the order, never the visible labels or stale click targets.
        // The active desktop might change while the bar is hidden.
        if (_groups.Count > 0)
            _hiddenOrder = _groups.Select(group => group with
            {
                Windows = group.Windows.Select(w => w with
                {
                    Title = "", Info = w.Info with { CaptionKey = "" }
                }).ToArray()
            }).ToArray();
        _groups = [];
        _lastScan = 0;
        PresentRunningApps();
    }

    private void StopSwitching()
    {
        _generation++;
        _appTimer.Stop();
        _appTimer.Tick -= CheckWindows;
        if (_switchKeyRegistered && _source is { IsDisposed: false })
            UnregisterHotKey(_source.Handle, SwitchKey);
        _switchKeyRegistered = false;
        _switcher?.Close();
        _groups = [];
        _hiddenOrder = [];
        _images = new SwitchIcons();
        _lastScan = 0;
        _lastExternal = 0;
        _unavailable = false;
        PresentRunningApps();
    }

    // Remember the focused app while the user interacts with Daybreak itself.
    private nint ExternalWindow()
    {
        nint current = WorkspaceWindows.Foreground;
        if (current != 0 && GetWindowThreadProcessId(current, out uint pid) != 0 && pid != Environment.ProcessId)
        {
            nint owner = GetAncestor(current, 3); // GA_ROOTOWNER for a visible dialog.
            _lastExternal = owner != 0 && GetWindowThreadProcessId(owner, out uint parent) != 0 && parent == pid
                ? owner : current;
        }
        return _lastExternal;
    }

    private void CheckWindows(object? sender, EventArgs e)
    {
        if (!ShowAppLists || _closing || _activating || _capturing || !_profile.ShowRunningApps) return;
        nint previous = _lastExternal;
        int interval = _switcher != null || IsMouseOver || TaskbarHovered ? 1000 : 3000;
        if (ExternalWindow() != previous || Environment.TickCount64 - _lastScan >= interval)
            RefreshRunningApps();
    }

    private async void RefreshRunningApps()
    {
        if (!ShowAppLists || _closing || _capturing || !_profile.ShowRunningApps) return;
        int generation = _generation;
        bool privacy = _profile.PrivateWindows;
        nint foreground = ExternalWindow();
        var old = _groups.Count == 0 ? _hiddenOrder : _groups;
        var icons = _images;
        _capturing = true;
        try
        {
            var next = await Task.Run(() =>
            {
                var apps = SwitchList.Build(WorkspaceWindows.CaptureForSwitching(privacy), foreground, privacy, old);
                return (Groups: apps, Images: SwitchIcons.Capture(apps, icons));
            });
            if (_closing || generation != _generation || !ShowAppLists) return;
            _unavailable = false;
            _groups = next.Groups;
            _hiddenOrder = [];
            _images = next.Images;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (_closing || generation != _generation) return;
            _groups = [];
            _images = new SwitchIcons();
            _unavailable = true;
        }
        finally
        {
            _capturing = false;
            if (generation != _generation) _lastScan = 0;
        }
        _lastScan = Environment.TickCount64;
        PresentRunningApps();
        _switcher?.Update(_groups, foreground, _unavailable);
    }

    private void ChooseApp(SwitchGroup? group)
    {
        if (_closing || !_profile.ShowRunningApps || !IsEnabled || _activating ||
            AllowPanelOpening?.Invoke() == false) return;
        _deskTray?.Close();
        _panel?.Close();
        if (group?.Windows.Count == 1)
        {
            ActivateWindow(group.Windows[0]);
            return;
        }
        string? key = group?.Key;
        if (_switcher != null && _switcher.GroupKey == key)
        {
            _switcher.Close();
            return;
        }
        ShowSwitcher(key);
    }

    private void ShowSwitcher(string? key)
    {
        _switcher?.Close();
        Reveal(true);
        _collapse.Stop();
        var panel = new WindowSwitcher(key, _profile.PrivateWindows, w => _images.Get(w));
        _switcher = panel;
        panel.SwitchRequested = window =>
        {
            if (_switcher == panel && !_closing && !_activating && AllowPanelOpening?.Invoke() != false)
                ActivateWindow(window);
        };
        panel.Closed += (_, _) =>
        {
            if (_switcher == panel) _switcher = null;
            DelayHide();
        };
        panel.Deactivated += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (_switcher == panel && !_activating && !panel.IsActive && !IsMouseOver && !TaskbarHovered && ContextMenu?.IsOpen != true)
                panel.Close();
        }, DispatcherPriority.Background);
        PositionSwitcher(panel);
        if (_groups.Count > 0) panel.Update(_groups, ExternalWindow());
        else panel.Notice("Checking open windows…");
        panel.Show();
        panel.Activate();
        RefreshRunningApps();
    }

    private void PositionSwitcher(WindowSwitcher panel)
    {
        var area = SystemParameters.WorkArea;
        const double gap = 8;
        double overlay = AutoHide ? BarWidth : 0;
        panel.Width = Math.Max(1, Math.Min(420, area.Width - overlay - 2 * gap));
        panel.Height = Math.Max(1, Math.Min(490, area.Height - 2 * gap));
        panel.Top = area.Top + Math.Max(0, (area.Height - panel.Height) / 2);
        panel.Left = Right ? area.Right - overlay - gap - panel.Width : area.Left + overlay + gap;
    }

    private async void ActivateWindow(LiveWindow window)
    {
        int generation = _generation;
        _activating = true;
        bool switched;
        try { switched = await WorkspaceWindows.ActivateAsync(window); }
        finally { _activating = false; }
        if (_closing || generation != _generation) return;
        if (switched)
        {
            _lastExternal = window.Handle;
            _switcher?.Close();
            DelayHide();
        }
        else
        {
            if (_switcher is { IsActive: false } && !IsMouseOver && !TaskbarHovered) _switcher.Close();
            if (_switcher == null && (WorkspaceWindows.Foreground == _source?.Handle || _taskbar?.IsActive == true))
                ShowSwitcher(null);
            _switcher?.Notice("Windows couldn’t bring this window forward. Try Alt+Tab.");
        }
        RefreshRunningApps();
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
}
