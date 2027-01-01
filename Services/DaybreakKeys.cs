using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Daybreak;

// Session-only shortcuts for Daybreak's guarded desktop. WH_KEYBOARD_LL runs
// in the installing thread on this desktop. It never enters another process.
// Only gesture actions cross to the UI. No text, key history or settings files.
internal sealed class DaybreakKeys : IDisposable
{
    private const uint Fire = 0x8001, ResetSwitch = 0x8002, Timer = 0x113, Quit = 0x12;
    private const ushort MenuMask = 0xe8; // Unassigned, non-printing virtual key.
    private const nuint Tag = 0x44424b26;
    private static readonly Input[] Mask = [MaskEvent(false), MaskEvent(true)];
    private static readonly Input[] ReleaseMask = [MaskEvent(true)];
    private readonly DaybreakKeysState _state;
    private readonly Func<bool> _available;
    private readonly Func<bool>? _canSwitch, _canStart;
    private readonly Action<DaybreakKeyAction> _post;
    private readonly ShortcutProc _handler;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private volatile bool _closing, _installed;
    private volatile uint _threadId;

    private DaybreakKeys(bool windowsKey, bool altTab, bool files, bool tasks, Func<bool> available,
        Action<DaybreakKeyAction> post, Func<bool>? canSwitch, Func<bool>? canStart)
    {
        _state = new(windowsKey, altTab, files, tasks);
        _available = available;
        _canSwitch = canSwitch;
        _canStart = canStart;
        _post = post;
        _handler = Shortcut;
        _thread = new Thread(Run) { Name = "Daybreak desktop shortcuts", IsBackground = true };
    }

    internal bool Running => _installed && !_closing && _thread.IsAlive;

    internal static DaybreakKeys? Start(bool windowsKey, bool altTab, Func<bool> available,
        Action<DaybreakKeyAction> post, Func<bool>? canSwitch = null, Func<bool>? canStart = null,
        bool files = false, bool tasks = false)
    {
        if ((!windowsKey && !altTab && !files && !tasks) || !OperatingSystem.IsWindows()) return null;
        var keys = new DaybreakKeys(windowsKey, altTab, files, tasks, available, post, canSwitch, canStart);
        keys._thread.Start();
        if (keys._ready.Wait(1500) && keys.Running) return keys;
        keys.Dispose();
        return null;
    }

    internal void CancelSwitch()
    {
        if (Running) PostThreadMessageW(_threadId, ResetSwitch, 0, 0);
    }

    private void Run()
    {
        nint hook = 0;
        nuint timer = 0;
        try
        {
            _threadId = GetCurrentThreadId();
            timer = SetTimer(0, 0, 500, 0);
            if (_closing || timer == 0 || !_available()) return;
            hook = SetWindowsHookExW(13, _handler, GetModuleHandleW(null), 0);
            if (hook == 0) return;
            _installed = true;
            _ready.Set();
            while (!_closing && GetMessageW(out var message, 0, 0, 0) > 0)
            {
                if (_closing || !_available()) break;
                if (message.Id == ResetSwitch) _state.CancelSwitch();
                else if (message.Id == Fire)
                {
                    // Run outside the hook. Calling SendInput while another
                    // hook is waiting for us can block both applications.
                    // A posted request can beat the async key-state update on
                    // a fast tap. The hook would already have cleared Pending
                    // had a real Win release or a second key arrived.
                    if (message.L != 0 && ((_state.Pending && (_canStart?.Invoke() ?? true)) || _state.Switching ||
                        (_state.FilesHeld && HeldWin())))
                    {
                        if (SendInput(2, Mask, Marshal.SizeOf<Input>()) == 1)
                            SendInput(1, ReleaseMask, Marshal.SizeOf<Input>());
                    }
                    if (message.W > 0) _post((DaybreakKeyAction)(message.W - 1));
                }
                else if (message.Id == Timer && message.W == (nint)timer)
                {
                    // A lock or a desktop change can take the release away.
                    if (_state.Switching && !Down(0x12))
                    {
                        _state.Reset();
                        _post(DaybreakKeyAction.Cancel);
                    }
                    else if ((_state.Pending && !HeldWin()) || (_state.FilesHeld && !Down(DaybreakKeysState.FileKey)) ||
                        (_state.EscapeHeld && !Down(DaybreakKeysState.Escape))) _state.Reset();
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* Fail open. */ }
        finally
        {
            _installed = false;
            if (hook != 0) UnhookWindowsHookEx(hook);
            if (timer != 0) KillTimer(0, timer);
            _ready.Set();
        }
    }

    private static bool Down(int key) => GetAsyncKeyState(key) < 0;
    private static bool HeldWin() => Down(DaybreakKeysState.LeftWin) || Down(DaybreakKeysState.RightWin);

    private nint Shortcut(int code, nint message, nint data)
    {
        try
        {
            if (!_closing && code == 0 && data != 0 && Handle(message, data)) return 1;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _state.Reset(); }
        return CallNextHookEx(0, code, message, data);
    }

    private bool Handle(nint message, nint data)
    {
        int key = Marshal.ReadInt32(data);
        bool down = message is 0x100 or 0x104; // WM_KEYDOWN / WM_SYSKEYDOWN
        if (key == MenuMask && Marshal.ReadIntPtr(data, 16) == (nint)Tag)
        {
            if (down) _state.MaskApplied();
            return false;
        }
        if (!_state.Tracking && key is not (DaybreakKeysState.LeftWin or DaybreakKeysState.RightWin
            or DaybreakKeysState.Tab) && !(key == DaybreakKeysState.Escape && _state.TasksEnabled) &&
            !(key is >=0x30 and <=0x39 or 0x5A or 0x52 && HeldWin()) && !(key == DaybreakKeysState.FileKey && _state.FilesEnabled && HeldWin())) return false;
        if (!_available()) { _state.Reset(); return false; }
        ShortcutModifiers mods = 0;
        if (key is >=0x30 and <=0x39 or 0x5A or 0x52 or DaybreakKeysState.LeftWin or DaybreakKeysState.RightWin or DaybreakKeysState.Tab or DaybreakKeysState.FileKey or DaybreakKeysState.Escape)
        {
            // The current event has not changed the async state yet. Test
            // modifiers only, never characters or keyboard-layout data.
            if (HeldWin()) mods |= ShortcutModifiers.Windows;
            if (Down(0x10)) mods |= ShortcutModifiers.Shift;
            if (Down(0x11)) mods |= ShortcutModifiers.Control;
            if (Down(0x12) || (Marshal.ReadInt32(data, 8) & 0x20) != 0) mods |= ShortcutModifiers.Alt;
        }
        var result = _state.Step(key, down, mods, _canSwitch?.Invoke() ?? true, _canStart?.Invoke() ?? true);
        if (result.Mask || result.Action.HasValue)
        {
            int action = result.Action is { } value ? (int)value + 1 : 0;
            if (!PostThreadMessageW(_threadId, Fire, action, result.Mask ? 1 : 0))
            {
                _state.Reset();
                return false;
            }
        }
        return result.Consume;
    }

    public void Dispose()
    {
        _closing = true;
        if (_threadId != 0 && _thread.IsAlive) PostThreadMessageW(_threadId, Quit, 0, 0);
        if (Thread.CurrentThread != _thread && _thread.Join(1000)) _ready.Dispose();
    }

    // The unassigned key marks Win/Alt as part of a combination, suppressing
    // the stock menu. The real key-up always passes through. If Windows
    // declines the mask, a Win tap stays with the native menu.
    private static Input MaskEvent(bool up) => new()
    {
        Type = 1, Data = new() { Key = new() { Code = MenuMask, Flags = up ? 2u : 0, Extra = Tag } }
    };
    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public InputData Data; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyInput Key;
        [FieldOffset(0)] public MouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInput { public ushort Code, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public nint Window; public uint Id; public nint W, L; public uint Time; public int X, Y; public uint Private; }
    private delegate nint ShortcutProc(int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern nint SetWindowsHookExW(int type, ShortcutProc handler, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint thread, uint msg, nint w, nint l);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Message message, nint window, uint first, uint last);
    [DllImport("user32.dll")] private static extern nuint SetTimer(nint window, nuint id, uint ms, nint proc);
    [DllImport("user32.dll")] private static extern bool KillTimer(nint window, nuint id);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, [In] Input[] events, int size);
}
