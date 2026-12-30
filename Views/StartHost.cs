using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Daybreak;

public partial class App
{
    private const int StartKeyId = 0x4443;
    private const int TasksKeyId = 0x4446;
    private bool _tasksRegistered;
    private Forms.ToolStripMenuItem? _tasksMenuItem;
    private HwndSource? _startSource;
    private string _registeredShortcut = "";
    private Forms.ToolStripMenuItem? _startMenuItem;
    private Launcher? _start;
    private AgentSearchSession? _chatSession;

    private void ConfigureStartShortcut()
    {
        UnregisterStartShortcut();
        uint key = _profile.StartShortcut switch { "Ctrl+Alt+Space" => 0x20, "Ctrl+Alt+D" => 0x44, _ => 0 };
        if (key != 0 || _profile.TaskManagerShortcut)
        {
            var hwnd = new WindowInteropHelper(_preview).Handle;
            if (HwndSource.FromHwnd(hwnd) is { } source)
            {
                _startSource = source;
                source.AddHook(HandleStartKey);
                if (key != 0 && RegisterHotKey(hwnd, StartKeyId, 0x4003, key))
                    _registeredShortcut = _profile.StartShortcut;
                _tasksRegistered = _profile.TaskManagerShortcut && RegisterHotKey(hwnd, TasksKeyId, 0x4003, 0x54);
            }
        }
        if (_startMenuItem != null) _startMenuItem.ShortcutKeyDisplayString = _registeredShortcut;
        if (_tasksMenuItem != null) _tasksMenuItem.ShortcutKeyDisplayString = _tasksRegistered ? "Ctrl+Alt+T" : "";
        _bar?.SetStartShortcut(_registeredShortcut);
    }

    private nint HandleStartKey(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        bool tasks = wParam == TasksKeyId && _tasksRegistered;
        if (message == 0x0312 && (tasks || (wParam == StartKeyId && _registeredShortcut.Length > 0)))
        {
            handled = true;
            Dispatcher.InvokeAsync(() => Dispatch(tasks ? "tasks" : "search"));
        }
        return 0;
    }

    private void UnregisterStartShortcut()
    {
        if (_startSource is { IsDisposed: false } source)
        {
            if (_registeredShortcut.Length > 0) UnregisterHotKey(source.Handle, StartKeyId);
            if (_tasksRegistered) UnregisterHotKey(source.Handle, TasksKeyId);
            source.RemoveHook(HandleStartKey);
        }
        _registeredShortcut = "";
        _tasksRegistered = false;
        _startSource = null;
    }

    private void ToggleStart(bool saveWorkspace = false, bool switchWork = false, bool workspaces = false,
        Workspace? restore = null, bool files = false, DesktopTaskbar? source = null, bool chats = false)
    {
        var bar = _bar;
        if (!switchWork) source ??= bar?.DefaultStartTaskbar;
        if (_start is { } previous)
        {
            bool same = previous.SwitchingWork == switchWork && previous.StartSource == source;
            previous.Close();
            if (same) return;
        }
        bar?.ClosePanel();
        var window = new Launcher(_profile, _allAgents, Dispatch, _registeredShortcut, () => bar?.PointerOverBars == true);
        window.InitialChats=chats;
        window.ConnectChats(_chatSession??=new(new(AgentPulse.LocalHome,Profile.Folder)));
        window.AgentFocus = _focus;
        window.Work = _work;
        window.Activity = _activity;
        window.InitialWorkspaces = workspaces;
        window.InitialRestore = restore;
        window.FileCache = _fileSearch;
        window.ShowFolder = ShowFiles;
        window.InitialFiles = files;
        if (switchWork) window.EnableWorkSwitcher();
        window.UpdateAttention(_attention);
        window.FocusChanged = PresentAgents;
        window.InitialSave = saveWorkspace;
        window.Restored = message =>
        {
            if (_bar != null) _notices.Post("workspace", "Workspace restore", "Restore finished. Check your windows and work profile.", "switch-work");
            else _tray?.ShowBalloonTip(4000, "Daybreak Workspaces", message, Forms.ToolTipIcon.Info);
        };
        window.RestoreSessionTabs = RestoreWorkspaceTabs;
        _start = window;
        window.Closed += (_, _) =>
        {
            if (_start == window) _start = null;
            if (_bar == bar) bar?.StartVisibility(false);
            if (!_terminating) _projects?.LibraryChanged();
        };
        bar?.StartVisibility(true, source != null);
        if (source == null) window.Position(bar);
        else window.AnchorTo(source);
        window.Show();
        window.Activate();
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint hwnd, int id);
}
