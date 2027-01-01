using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Daybreak;

internal sealed partial class ShellHome
{
    private readonly List<string> _switchOrder = [];
    private ShellSwitchView? _switchView;
    private DaybreakKeys? _trialKeys;
    private volatile bool _canCycle;
    private volatile bool _keysAvailable;
    private volatile bool _shortcutDesktopLost;
    private bool _resumeShortcuts;
    private long _shellKeyBeat;
    private bool _showShellPreviews = true;
    internal string? SwitchDesktop { get; set; }

    internal bool ShowShellPreviews
    {
        get => _showShellPreviews;
        set { if (_showShellPreviews != value) { _showShellPreviews = value; DismissSwitch(); } }
    }

    private bool PreviewsAllowed => ShowShellPreviews && !_shellEvents.Private;
    internal bool CanUseShellShortcuts => _trial && !_closing && _taskbar?.IsVisible == true &&
        (_replacement ? ReplacementActive :
            _apps != null && SwitchDesktop is { } name && name.StartsWith("DaybreakTrial-", StringComparison.Ordinal) &&
            Guid.TryParseExact(name["DaybreakTrial-".Length..], "N", out _) &&
            TrialDesktop.On(name) && TrialDesktop.Active(name));

    // A trial name can never unlock shortcuts on Default. The supervised
    // replacement requires its own authority and a live, visible taskbar.
    internal bool ShellShortcuts
    {
        get => _trialKeys?.Running == true;
        set
        {
            _resumeShortcuts = false;
            if (value == ShellShortcuts && (_trialKeys == null || value)) return;
            StopShellKeys();
            if (!value || !CanUseShellShortcuts) return;
            string? desktop = SwitchDesktop;
            ShellSwitchTick();
            DaybreakKeys? keys = null;
            _shortcutDesktopLost = false;
            bool Active()
            {
                if (!_replacement) return desktop != null && TrialDesktop.On(desktop) && TrialDesktop.Active(desktop);
                if (ReplacementActive) return true;
                _shortcutDesktopLost = true;
                return false;
            }
            bool Ready() => _keysAvailable && Environment.TickCount64 - Interlocked.Read(ref _shellKeyBeat) < 3000;
            keys = DaybreakKeys.Start(true,true,Active,action =>
            {
                Dispatcher.InvokeAsync(() =>
                {
                    if (keys == null || keys != _trialKeys || !CanUseShellShortcuts) return;
                    ShellKey(action);
                }, DispatcherPriority.Input);
            }, () => Ready() && _canCycle, Ready, files:true, tasks:true);
            _trialKeys = keys;
            if (keys == null) ShowAppNotice("Shortcut registration failed. Use the Daybreak taskbar instead.");
        }
    }

    private void StopShellKeys()
    {
        var old = _trialKeys;
        _trialKeys = null;
        _keysAvailable = false;
        _canCycle = false;
        old?.Dispose();
        if (_switchView?.Cycle == true) DismissSwitch();
    }

    internal void ShellSwitchTick()
    {
        // Keep lease loss/return independent of event delivery, including lock and resume.
        if (_installedWatch != null && _installedReady != InstalledReady) RefreshInstalledApps();
        Interlocked.Exchange(ref _shellKeyBeat,Environment.TickCount64);
        if (_trialKeys is { Running:false })
        {
            StopShellKeys();
            // A lock or UAC prompt changes the input desktop. Resume only an
            // already enabled set after the same supervisor confirms Default.
            _resumeShortcuts = _replacement && _shortcutDesktopLost;
            if (!_closing && !_resumeShortcuts) ShowAppNotice("Shell shortcuts stopped. Re-enable them in this session if needed.");
        }
        if (_resumeShortcuts && CanUseShellShortcuts) ShellShortcuts = true;
        _keysAvailable = IsEnabled && !_closing && (!_replacement || CanUseShellShortcuts);
        if (_keysAvailable) _canCycle = CanCycle;
        else _canCycle = false;
        if (!PreviewsAllowed && (_hover != null || _switchView?.HasPreviews == true)) DismissSwitch();
        if (_hover?.Target is { } item && !StillHere(item)) HideHover();
        if (_switchView?.Target is { } target && !StillHere(target)) DismissSwitch();
    }

    private bool CanCycle => _tools.Count != 0 || (_replacement ? InstalledWindows.Count != 0 : RunningApps().Any());

    private void ShellKey(DaybreakKeyAction action)
    {
        if (_closing || !IsEnabled) { DismissSwitch(); return; }
        if(action is >=DaybreakKeyAction.Slot1 and <=DaybreakKeyAction.Slot10){DismissSwitch();DockFrame.InvokeSlot(action);return;}
        switch (action)
        {
            case DaybreakKeyAction.Next:
            case DaybreakKeyAction.Previous:
                bool reverse = action == DaybreakKeyAction.Previous;
                if (_switchView?.Cycle == true) _switchView.Move(reverse);
                else ShowSwitcher(true,reverse);
                break;
            case DaybreakKeyAction.Accept:
                if (_switchView?.Cycle == true) _switchView.Accept();
                break;
            case DaybreakKeyAction.Cancel:
                DismissSwitch();
                break;
            case DaybreakKeyAction.Arrange:
                DismissSwitch();OpenArrange();break;
            case DaybreakKeyAction.Run:
                DismissSwitch();
                if(ReplacementActive)RunBox.ShowPath(this);
                break;
            case DaybreakKeyAction.Start:
                DismissSwitch();
                if (_start?.IsOpen == true) CloseStart(); else ShowStart();
                break;
            case DaybreakKeyAction.Files:
            case DaybreakKeyAction.Tasks:
                DismissSwitch();
                OpenTool(action == DaybreakKeyAction.Files ? "files" : "tasks");
                break;
        }
    }

    private ShellTarget[] Targets()
    {
        var rows = new List<ShellTarget>();
        foreach (var (key,window) in _tools)
        {
            if (!window.IsEnabled || !window.IsLoaded) continue;
            nint handle = new WindowInteropHelper(window).Handle;
            if (handle == 0) continue;
            string state = !window.IsVisible || window.WindowState == WindowState.Minimized ? "Minimised" :
                window.IsActive ? "Active" : window.WindowState == WindowState.Maximized ? "Maximised" : "Open";
            rows.Add(new(key,ToolName(key),state,handle,(uint)Environment.ProcessId,window));
        }
        if (_replacement && ReplacementActive)
            rows.AddRange(InstalledTargets());
        else if (_trial && _apps != null)
            foreach (var app in _apps.Arrangeable())
            {
                string state = _apps.State(app.Key) switch
                {
                    TrialAppState.Minimised => "Minimised", TrialAppState.Active => "Active", _ => "Open"
                };
                rows.Add(new(app.Key,app.Name,state,app.Handle,(uint)app.Pid,null));
            }
        return rows.OrderByDescending(r => r.State=="Active")
            .ThenBy(r => _switchOrder.IndexOf(r.Key) is var index && index>=0 ? index : int.MaxValue).ToArray();
    }

    private bool StillHere(ShellTarget target)
    {
        if (_closing || !IsEnabled) return false;
        if (target.Tool is { } window)
            return Tool(target.Key) == window && window.IsEnabled && window.IsLoaded &&
                new WindowInteropHelper(window).Handle == target.Handle;
        if (_replacement) return ReplacementActive && IsInstalledTarget(target);
        return _trial && _apps?.CanArrange(target.Key,target.Handle,(int)target.Pid) == true;
    }

    private void SwitchTo(ShellTarget target)
    {
        if (!StillHere(target)) return;
        if (target.Tool != null) OpenTool(target.Key);
        else if (_replacement) _ = ActivateInstalled(target);
        else _apps!.ActivateExisting(target.Key,target.Handle,(int)target.Pid);
    }

    private void ConfirmClose(ShellTarget target)
    {
        if (!StillHere(target)) return;
        if (MessageBox.Show(this,$"Close {target.Name}? Unsaved work may be lost.","Daybreak Shell",
            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes ||
            !StillHere(target)) return;
        if (target.Tool != null) target.Tool.Close();
        else if (_replacement) CloseInstalled(target);
        else CloseApp(target.Key);
    }

    internal void OpenSwitcher()
    {
        if (_switchView != null) { DismissSwitch(); return; }
        ShowSwitcher(false,false);
    }

    private void ShowSwitcher(bool cycle,bool reverse)
    {
        if (_closing || !IsVisible || !IsEnabled) return;
        CloseStart();
        CloseTray();
        DismissSwitch();
        var rows = Targets();
        if (rows.Length==0) { ShowAppNotice("No open windows. Open a tool in Start."); return; }
        int index = cycle && rows[0].State=="Active" ? AltTabOrder.Next(rows.Length,0,reverse) :
            reverse ? rows.Length-1 : 0;
        var panel = new ShellSwitchView(rows,index,TrayArea(),PreviewsAllowed,cycle,StillHere,SwitchTo);
        if (!cycle) panel.CloseSelected = ConfirmClose;
        _switchView = panel;
        panel.Closed += (_,_) =>
        {
            if (_switchView == panel) _switchView = null;
            if (cycle) _trialKeys?.CancelSwitch();
        };
        panel.Show();
        if (!cycle && panel.IsVisible) panel.Activate();
    }

    private void DismissSwitch()
    {
        HideHover();
        var previous = _switchView;
        _switchView = null;
        previous?.Close();
    }

    private void DisposeSwitcher()
    {
        foreach(var strip in _windowStrips.Keys)strip.Cancel();
        StopShellKeys();
        DismissSwitch();
        _hoverTimer.Tick -= HoverTick;
        _hoverTimer.Stop();
    }
}
