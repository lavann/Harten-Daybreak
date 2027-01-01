using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Daybreak;

public partial class App
{
    // A saved preference alone never takes over a shortcut. The recovery
    // process, tray host and primary taskbar must all be running.
    private void ConfigureDesktopKeys()
    {
        if (_bar == null) return;
        _bar.ReleaseDesktopKeys();
        if (_guard is not { } guard || _nativeTray is not { Running: true } tray || !_profile.DaybreakOnly) return;
        if (!_bar.StartDesktopKeys(guard, tray, () => !_dialogOpen, () => DispatchCommand("search", _bar?.PrimaryStartBar),
            () => Dispatch("daybreak-files"), () => Dispatch("tasks")))
            TaskbarWarning("Windows retained its shortcuts. Use the taskbar or Ctrl+Alt+W to switch windows.");
    }
}

internal sealed partial class CommandBar
{
    private DaybreakKeys? _keys;
    private AltTabPanel? _cycle;
    private volatile bool _cycleReady;
    private long _keyBeat;
    internal DesktopTaskbar? PrimaryStartBar => _taskbar;

    internal void ShortcutHeartbeat() => Interlocked.Exchange(ref _keyBeat, Environment.TickCount64);

    internal bool StartDesktopKeys(TaskbarGuard guard, NativeTrayHost tray, Func<bool> idle, Action start, Action files, Action tasks)
    {
        bool win = _profile.WindowsKeyStart;
        bool alt = _profile.AltTabSwitcher && _profile.ShowRunningApps;
        bool winFiles = _profile.WindowsKeyFiles;
        bool replaceTasks = _profile.TaskManagerOverride;
        if (!win && !alt && !winFiles && !replaceTasks) return true;
        if (_closing || !HasTaskbar || _keys != null) return false;
        ShortcutHeartbeat();
        bool Available() => !guard.Releasing && tray.Running;
        DaybreakKeys? owner = null;
        void Post(DaybreakKeyAction action)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (_closing || _keys == null || owner != _keys || !Available() || !HasTaskbar) return;
                if (action == DaybreakKeyAction.Cancel || !idle() || !IsEnabled)
                {
                    CancelCycle();
                    return;
                }
                if(action==DaybreakKeyAction.Arrange){CancelCycle();HidePreviews();ShowArrange();return;}
                if(action==DaybreakKeyAction.Run){CancelCycle();HidePreviews();RunBox.ShowPath(null);return;}
                if(action is >=DaybreakKeyAction.Slot1 and <=DaybreakKeyAction.Slot10)
                {CancelCycle();HidePreviews();_taskbar?.Surface.InvokeSlot(action);return;}
                if (action is DaybreakKeyAction.Start or DaybreakKeyAction.Files or DaybreakKeyAction.Tasks)
                {
                    CancelCycle();
                    HidePreviews();
                    if (action == DaybreakKeyAction.Tasks) tasks();
                    else if (action == DaybreakKeyAction.Files) files();
                    else start();
                    return;
                }
                if (action == DaybreakKeyAction.Accept) FinishCycle();
                else if (action is DaybreakKeyAction.Next or DaybreakKeyAction.Previous)
                    Cycle(action == DaybreakKeyAction.Previous);
            }, DispatcherPriority.Input);
        }
        bool Ready() => idle() && Environment.TickCount64 - Interlocked.Read(ref _keyBeat) < 3000;
        owner = DaybreakKeys.Start(win, alt, Available, Post, () => Ready() && _cycleReady, Ready, winFiles, replaceTasks);
        _keys = owner;
        if (owner != null) _taskbar?.ShowDesktopKeys(win, alt, winFiles);
        return owner != null;
    }

    internal void ReleaseDesktopKeys()
    {
        var previous = _keys;
        _keys = null;
        _taskbar?.ShowDesktopKeys(false, false);
        previous?.Dispose();
        CancelCycle();
    }

    internal bool KeysStopped => _keys is { Running: false };

    private void ConfigurePreviews()
    {
        if (_taskbar != null) SetupPreviews(_taskbar);
        foreach (var extra in _extras.Values) SetupPreviews(extra);
    }

    private void SetupPreviews(DesktopTaskbar bar)
    {
        bar.PreviewsEnabled = _profile.ShowRunningApps && _profile.TaskbarPreviews && !_profile.PrivateWindows;
        bar.PreviewSelected = window =>
        {
            if (_closing || !bar.PreviewsEnabled || !bar.IsVisible || _profile.PrivateWindows) return;
            ChooseApp(new SwitchGroup(window.Info.AppKey, window.Info.App, [window], false));
        };
    }

    private void HidePreviews()
    {
        _taskbar?.HidePreview();
        foreach (var extra in _extras.Values) extra.HidePreview();
    }

    // The taskbar groups stay in their pinned order. Only this short-lived
    // overlay follows the desktop's current foreground and stacking order.
    private void Cycle(bool reverse)
    {
        if (_cycle != null)
        {
            _cycle.Select(AltTabOrder.Next(_cycle.Count, _cycle.Selected, reverse));
            return;
        }
        if (_activating || !_cycleReady || AllowPanelOpening?.Invoke() == false) return;
        ClosePanel();
        _pins?.CloseJumpList();
        nint foreground = WorkspaceWindows.Foreground;
        var own = LocalTools().Select((w, i) => new CycleTarget(new WindowInteropHelper(w).Handle,
            "Daybreak", _profile.PrivateWindows ? $"Window {i + 1}" : w.Title, null)).ToArray();
        var order = new List<nint>();
        if (!EnumWindows((handle, _) => { order.Add(handle); return true; }, 0)) return;
        var targets = AltTabOrder.Build(_groups, own, order, foreground, _profile.PrivateWindows);
        if (targets.Length == 0) { _keys?.CancelSwitch(); RefreshRunningApps(); return; }
        int first = AltTabOrder.Next(targets.Length, targets[0].Handle == foreground ? 0 : -1, reverse);
        var area = Forms.Screen.FromHandle(foreground).WorkingArea;
        var scale = VisualTreeHelper.GetDpi(this);
        var work = new Rect(area.Left / scale.DpiScaleX, area.Top / scale.DpiScaleY,
            area.Width / scale.DpiScaleX, area.Height / scale.DpiScaleY);
        var panel = new AltTabPanel(targets, first, _profile.TaskbarPreviews && !_profile.PrivateWindows, work, _images.Get);
        _cycle = panel;
        panel.Chosen = i =>
        {
            if (_cycle != panel) return;
            panel.Select(i);
            _keys?.CancelSwitch();
            FinishCycle();
        };
        panel.Closed += (_, _) =>
        {
            if (_cycle == panel) { _cycle = null; _keys?.CancelSwitch(); }
        };
        // A quick Alt+Tab switches straight away without flashing a full
        // overlay. Input events still advance the selected target immediately.
        var delay = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(90) };
        delay.Tick += (_, _) =>
        {
            delay.Stop();
            if (_cycle == panel && !_closing) panel.Show();
        };
        delay.Start();
    }

    private static IEnumerable<Window> LocalTools() => Application.Current.Windows.OfType<Window>()
        .Where(w => w.IsVisible && w.IsEnabled && w.ShowInTaskbar && w is not AltTabPanel);

    private void FinishCycle()
    {
        if (_cycle == null) return;
        var target = _cycle.Target;
        DismissCycle();
        if (_closing || !_profile.ShowRunningApps || _activating || AllowPanelOpening?.Invoke() == false) return;
        if (target.External != null)
        {
            // ActivateAsync rechecks process, desktop and session identity.
            ActivateWindow(target.External);
            return;
        }
        var local = LocalTools().FirstOrDefault(w => new WindowInteropHelper(w).Handle == target.Handle);
        if (local == null) return;
        if (local.WindowState == WindowState.Minimized) local.WindowState = WindowState.Normal;
        local.Activate();
    }

    private void DismissCycle()
    {
        var view = _cycle;
        _cycle = null;
        view?.Close();
    }

    private void CancelCycle()
    {
        if (_cycle == null) return;
        DismissCycle();
        _keys?.CancelSwitch();
    }

    private delegate bool EnumerateSurface(nint handle, nint param);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumerateSurface callback, nint param);
}
