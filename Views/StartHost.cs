using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Daybreak;

public partial class App
{
    private const int StartKeyId = 0x4443;
    private HwndSource? _startSource;
    private string _registeredShortcut = "";
    private Forms.ToolStripMenuItem? _startMenuItem;
    private Launcher? _start;

    private void ConfigureStartShortcut()
    {
        UnregisterStartShortcut();
        uint key = _profile.StartShortcut switch { "Ctrl+Alt+Space" => 0x20, "Ctrl+Alt+D" => 0x44, _ => 0 };
        if (key != 0)
        {
            var hwnd = new WindowInteropHelper(_preview).Handle;
            if (HwndSource.FromHwnd(hwnd) is { } source && RegisterHotKey(hwnd, StartKeyId, 0x4003, key))
            {
                _startSource = source;
                source.AddHook(HandleStartKey);
                _registeredShortcut = _profile.StartShortcut;
            }
        }
        if (_startMenuItem != null) _startMenuItem.ShortcutKeyDisplayString = _registeredShortcut;
        _bar?.SetStartShortcut(_registeredShortcut);
    }

    private nint HandleStartKey(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && wParam == StartKeyId)
        {
            handled = true;
            Dispatcher.InvokeAsync(() => Dispatch("search"));
        }
        return 0;
    }

    private void UnregisterStartShortcut()
    {
        if (_startSource is { IsDisposed: false } source)
        {
            UnregisterHotKey(source.Handle, StartKeyId);
            source.RemoveHook(HandleStartKey);
        }
        _registeredShortcut = "";
        _startSource = null;
    }

    private void ToggleStart(bool saveWorkspace = false)
    {
        if (_start != null) { _start.Close(); return; }
        var bar = _bar;
        bar?.ClosePanel();
        var window = new Launcher(_profile, _allAgents, Dispatch, _registeredShortcut, () => bar?.IsMouseOver == true);
        window.AgentFocus = _focus;
        window.UpdateAttention(_attention);
        window.FocusChanged = PresentAgents;
        window.InitialSave = saveWorkspace;
        window.Restored = message => _tray?.ShowBalloonTip(4000, "Daybreak Workspaces", message, Forms.ToolTipIcon.Info);
        _start = window;
        window.Closed += (_, _) =>
        {
            if (_start == window) _start = null;
            if (_bar == bar) bar?.StartVisibility(false);
        };
        bar?.StartVisibility(true);
        window.Position(bar);
        window.Show();
        window.Activate();
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint hwnd, int id);
}
