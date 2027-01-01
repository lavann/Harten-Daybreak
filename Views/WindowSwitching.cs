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
    private WindowWatch? _windows;
    internal string? WindowStats => _windows?.Summary;
    private WindowSwitcher? _switcher;
    // null is the global sidebar/hotkey picker, empty is the primary taskbar.
    private string? _switcherDevice;
    private IReadOnlyList<SwitchGroup> _groups = [];
    private IReadOnlyList<SwitchGroup> _hiddenOrder = [];
    private SwitchIcons _images = new();
    private bool _switchKeyRegistered, _capturing, _activating, _unavailable;
    private nint _lastExternal;
    private nint _presentedFront;
    private int _generation;
    private bool ShowAppLists => _shown || HasTaskbar;

    private void PresentRunningApps()
    {
        _cycleReady = _profile.ShowRunningApps && !_unavailable && (_groups.Count != 0 || LocalTools().Any());
        if (!CodexMode) _strip.Apps.Update(_groups, _images.Get, Right, _switchKeyRegistered, _unavailable);
        if (_taskbar!=null && !_unavailable) ActivePins?.Store.Reconcile(_groups.Select(group=>group.Key));
        _taskbar?.UpdateApps(_profile.ShowRunningApps, GroupsFor(""), _images.Get, _switchKeyRegistered, _unavailable, ActivePins);
        foreach (var (device, bar) in _extras)
            bar.UpdateApps(_profile.ShowRunningApps, GroupsFor(device), _images.Get, _switchKeyRegistered, _unavailable, ActivePins);
        _switcher?.Update(GroupsFor(_switcherDevice), _lastExternal, _unavailable);
    }

    private IReadOnlyList<SwitchGroup> GroupsFor(string? device) =>
        TaskbarGroups(_groups, device, _extras.Keys, _lastExternal);

    // Filter the shared scan, retaining duplicate labels, privacy-safe numbers
    // and window identities. An unmounted display stays on the primary bar.
    internal static IReadOnlyList<SwitchGroup> TaskbarGroups(IReadOnlyList<SwitchGroup> groups, string? device,
        IReadOnlyCollection<string> mounted, nint foreground)
    {
        if (device == null || (device.Length == 0 && mounted.Count == 0)) return groups;
        var result = new List<SwitchGroup>();
        foreach (var group in groups)
        {
            var windows = new List<LiveWindow>();
            var numbers = new List<int>();
            for (int i = 0; i < group.Windows.Count; i++)
            {
                var window = group.Windows[i];
                if (device.Length == 0 ? mounted.Contains(window.Info.Device, StringComparer.OrdinalIgnoreCase) :
                    !string.Equals(window.Info.Device, device, StringComparison.OrdinalIgnoreCase)) continue;
                windows.Add(window);
                numbers.Add(i < group.WindowNumbers.Count ? group.WindowNumbers[i] : i + 1);
            }
            if (windows.Count > 0)
                result.Add(group with { Windows = windows, WindowNumbers = numbers, Active = windows.Any(w => w.Handle == foreground) });
        }
        return result;
    }

    private void ConfigureSwitching()
    {
        StopSwitching();
        if (!_profile.ShowRunningApps || _closing || _source == null) return;
        _switchKeyRegistered = _profile.WindowShortcut && RegisterHotKey(_source.Handle, SwitchKey, 0x4003, 0x57);
        PresentRunningApps();
        if (ShowAppLists) ResumeSwitching();
    }

    private void ResumeSwitching()
    {
        if (!_profile.ShowRunningApps || _closing || _windows != null) return;
        _windows = new(RefreshRunningApps);
        RefreshRunningApps();
    }

    private void SuspendSwitching()
    {
        if (HasTaskbar) return;
        _windows?.Dispose();
        _windows = null;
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
        _presentedFront = 0;
        PresentRunningApps();
    }

    private void StopSwitching()
    {
        CancelCycle();
        _generation++;
        _windows?.Dispose();
        _windows = null;
        if (_switchKeyRegistered && _source is { IsDisposed: false })
            UnregisterHotKey(_source.Handle, SwitchKey);
        _switchKeyRegistered = false;
        _switcher?.Close();
        _groups = [];
        _hiddenOrder = [];
        _images = new SwitchIcons();
        _presentedFront = 0;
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

    private async void RefreshRunningApps()
    {
        if (!ShowAppLists || _closing || !_profile.ShowRunningApps || _windows is not { } watch) return;
        if (_capturing || _activating) { watch.Request(); return; }
        int generation = _generation;
        bool privacy = _profile.PrivateWindows;
        nint foreground = ExternalWindow();
        var old = _groups.Count == 0 ? _hiddenOrder : _groups;
        var icons = _images;
        _capturing = true;
        watch.Begin(privacy);
        bool changed = false;
        try
        {
            var next = await Task.Run(() =>
            {
                using var cpuScope = DaybreakCpu.Measure(CpuArea.Windows);
                var apps = SwitchList.Build(WorkspaceWindows.CaptureForSwitching(privacy), foreground, privacy, old);
                bool same = SwitchList.Same(old, apps);
                return (Groups: apps, Images: same ? icons : SwitchIcons.Capture(apps, icons), Same: same);
            });
            if (_closing || generation != _generation || !ShowAppLists) return;
            changed = _unavailable || !next.Same || _presentedFront != foreground || _hiddenOrder.Count != 0;
            _unavailable = false;
            _presentedFront = foreground;
            _groups = next.Groups;
            _hiddenOrder = [];
            _images = next.Images;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (_closing || generation != _generation) return;
            changed = !_unavailable;
            _groups = [];
            _images = new SwitchIcons();
            _unavailable = true;
            watch.Retry();
        }
        finally
        {
            _capturing = false;
            if (generation == _generation && !_closing)
            {
                if (changed) PresentRunningApps();
                else
                {
                    _cycleReady = !_unavailable && (_groups.Count != 0 || LocalTools().Any());
                    _switcher?.Update(GroupsFor(_switcherDevice), _lastExternal, _unavailable);
                }
            }
            watch.End(_groups, changed);
        }
    }

    private void ChoosePrimaryApp(SwitchGroup? group) =>
        ChooseApp(group, _extras.Count == 0 ? null : "", _taskbar?.ClickForeground ?? 0);
    private void ChooseApp(SwitchGroup? group) => ChooseApp(group, null);

    private void ChooseApp(SwitchGroup? group, string? device, nint taskbarForeground = 0)
    {
        if (_closing || !_profile.ShowRunningApps || !IsEnabled || _activating ||
            AllowPanelOpening?.Invoke() == false) return;
        _deskTray?.Close();
        _panel?.Close();
        if (group?.Windows.Count == 1)
        {
            SelectWindow(group.Windows[0], group.ShouldMinimise(taskbarForeground));
            return;
        }
        string? key = group?.Key;
        if (_switcher != null && _switcher.GroupKey == key && _switcherDevice == device)
        {
            _switcher.Close();
            return;
        }
        ShowSwitcher(key, device);
    }

    private void ShowSwitcher(string? key, string? device = null)
    {
        _switcher?.Close();
        Reveal(true);
        _collapse.Stop();
        var panel = new WindowSwitcher(key, _profile.PrivateWindows, w => _images.Get(w), HasTaskbar ? ActivePins : null);
        _switcher = panel;
        if(_profile.DaybreakOnly)panel.RecoverBar=()=>
        {
            if(_switcher!=panel || _closing || _activating || !_profile.DaybreakOnly)return;
            panel.Close();
            Queue("restore-windows-taskbar");
        };
        _switcherDevice = device;
        panel.ArrangeRequested = window =>
        {
            if (_switcher != panel || _closing || _activating) return;
            panel.Close();
            OpenArrange(null, window.Handle);
        };
        panel.SwitchRequested = window =>
        {
            if (_switcher == panel && !_closing && !_activating && AllowPanelOpening?.Invoke() != false)
                ActivateWindow(window);
        };
        panel.Closed += (_, _) =>
        {
            if (_switcher == panel) { _switcher = null; _switcherDevice = null; }
            DelayHide();
        };
        panel.Deactivated += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (_switcher == panel && !_activating && !panel.IsActive && !panel.AppMenuOpen &&
                !IsMouseOver && !TaskbarHovered && ContextMenu?.IsOpen != true)
                panel.Close();
        }, DispatcherPriority.Background);
        PositionSwitcher(panel);
        if (_groups.Count > 0)
        {
            nint foreground = ExternalWindow();
            panel.Update(GroupsFor(device), foreground);
        }
        else panel.Notice("Checking open windows…");
        panel.Show();
        if (!string.IsNullOrEmpty(_switcherDevice)) PositionSwitcher(panel);
        panel.Activate();
        RefreshRunningApps();
    }

    private void PositionSwitcher(WindowSwitcher panel)
    {
        var area = SystemParameters.WorkArea;
        const double gap = 8;
        bool secondary = false;
        if (!string.IsNullOrEmpty(_switcherDevice) && _extras.TryGetValue(_switcherDevice, out var bar))
        {
            try
            {
                area = bar.TrayArea(panel.IsLoaded ? panel : this);
                secondary = true;
            }
            catch (InvalidOperationException) { }
        }
        if (!secondary && _taskbar is { Reserved: true } primary)
        {
            try { area = primary.TrayArea(panel.IsLoaded ? panel : this); }
            catch (InvalidOperationException) { }
        }
        double overlay = !secondary && AutoHide ? BarWidth : 0;
        panel.Width = Math.Max(1, Math.Min(420, area.Width - overlay - 2 * gap));
        panel.Height = Math.Max(1, Math.Min(490, area.Height - 2 * gap));
        panel.Top = area.Top + Math.Max(0, (area.Height - panel.Height) / 2);
        panel.Left = Right ? area.Right - overlay - gap - panel.Width : area.Left + overlay + gap;
    }

    private void ActivateWindow(LiveWindow window) => SelectWindow(window, false);

    private async void SelectWindow(LiveWindow window, bool minimise)
    {
        int generation = _generation;
        _activating = true;
        bool switched;
        try
        {
            switched = minimise ? await WorkspaceWindows.MinimiseAsync(window) :
                await WorkspaceWindows.ActivateAsync(window);
        }
        finally { _activating = false; }
        if (_closing || generation != _generation) return;
        if (switched)
        {
            _lastExternal = minimise ? 0 : window.Handle;
            _switcher?.Close();
            DelayHide();
        }
        else
        {
            if (_switcher is { IsActive: false } && !IsMouseOver && !TaskbarHovered) _switcher.Close();
            if (_switcher == null && (WorkspaceWindows.Foreground == _source?.Handle || _taskbar?.IsActive == true ||
                _extras.Values.Any(bar => bar.IsActive)))
                ShowSwitcher(null);
            if(minimise)_switcher?.Notice("Windows couldn’t minimise this window. Check for an open dialog.");
            else _switcher?.SwitchFailed();
        }
        RefreshRunningApps();
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
}
