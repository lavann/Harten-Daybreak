using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Daybreak;

internal sealed record TrayApp(nint Owner, uint Process, uint Thread, uint Id, Guid Guid,
    uint Callback, uint Version, string Name, BitmapSource? Image, bool Hidden)
{
    // A registration survives metadata changes, never a delete followed by an
    // add with the same HWND and icon ID.
    internal long Registration { get; init; }
    public override string ToString() => "Tray app";
}

// Keep native messages off the WPF thread so a stalled UI cannot strand
// the tray during watchdog recovery. Command Centre cooperates with Explorer.
// An independent shell may only start and remain on a vacant default desktop.
internal sealed class NativeTrayHost : IDisposable
{
    private const string Class = "Shell_TrayWnd";
    private const uint CopyData = 0x4a, Timer = 0x113, NotifyState = 0x4ef;
    private readonly Thread _thread;
    private readonly Func<bool> _recovering;
    private readonly bool _replacement;
    private readonly Action? _notify;
    private long _nextNotice;
    private readonly ManualResetEventSlim _ready = new();
    private readonly List<TrayApp> _apps = [];
    private readonly WindowProc _proc;
    private volatile bool _closing;
    private nint _window, _explorer;
    private int _signal, _tick, _revision;
    private static nint _attached;
    private static int _appbarDepth;
    internal static bool Hosting => Volatile.Read(ref _attached) != 0;

    // Explorer owns the desktop work area. A relayed SHAppBarMessage can
    // report success without changing an existing reservation when our own
    // tray is first in Shell_TrayWnd lookup order. Yield only our invisible
    // host during the synchronous negotiation. Keep its icons and guard live.
    internal static T WithExplorerAppBar<T>(Func<T> negotiate)
    {
        nint tray = Volatile.Read(ref _attached);
        nint explorer = WindowsTaskbar.ShellTaskbar();
        if (tray == 0 || explorer == 0) return negotiate();
        bool Ours() => Volatile.Read(ref _attached) == tray &&
            GetWindowThreadProcessId(tray, out var pid) != 0 && pid == Environment.ProcessId;
        const uint noMoveSizeOrActivate = 0x13;
        bool restore = false;
        Interlocked.Increment(ref _appbarDepth);
        try
        {
            if (FindWindowW(Class, null) == tray && Ours())
                restore = SetWindowPos(tray, 1, 0, 0, 0, 0, noMoveSizeOrActivate); // HWND_BOTTOM
            if (FindWindowW(Class, null) != explorer || WindowsTaskbar.ShellTaskbar() != explorer)
                throw new InvalidOperationException("Explorer is unavailable for the taskbar reservation.");
            return negotiate();
        }
        finally
        {
            if (restore && Ours())
                SetWindowPos(tray, -1, 0, 0, 0, 0, noMoveSizeOrActivate); // HWND_TOPMOST
            Interlocked.Decrement(ref _appbarDepth);
        }
    }
    private (TrayApp? App, int X, int Y) _last;

    private NativeTrayHost(Func<bool> recovering, bool replacement, Action? notify)
    {
        _recovering = recovering;
        _replacement = replacement;
        _notify = notify;
        _proc = Receive;
        _thread = new Thread(Run) { Name = "Daybreak notification area", IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    internal static NativeTrayHost? Start(Func<bool> recovering) => Launch(new(recovering, false, null));

    internal static NativeTrayHost? StartReplacement(Action notify)
    {
        // Verify the caller's desktop too. A fresh thread can be assigned a
        // different desktop from the UI thread that asked for a tray.
        if (Hosting || !TrialDesktop.ConsoleAvailable() || !VacantExcept(0)) return null;
        return Launch(new(static () => false, true, notify));
    }

    private static NativeTrayHost? Launch(NativeTrayHost host)
    {
        host._thread.Start();
        if (host._ready.Wait(3000) && host.Running) return host;
        host.Dispose();
        return null;
    }

    private static bool VacantExcept(nint ourTray) =>
        ReplacementTray.CanHost(TrialDesktop.On(TrialDesktop.Home), GetShellWindow(), FindWindowW(Class, null),
            ourTray == 0 ? 0 : FindWindowExW(0, ourTray, Class, null), ourTray) &&
        FindWindowW("Shell_SecondaryTrayWnd", null) == 0;

    internal bool Running => !_closing && _thread.IsAlive && Volatile.Read(ref _window) != 0;
    internal int Revision => Volatile.Read(ref _revision);
    internal int LastPacketSize { get; private set; }
    internal string SampleResult { get; private set; } = "no sample";
    private int _claims;
    private int _getState, _getPosition;
    private readonly TrayHandoff _handoff = new();
    private bool _announced;
    private int _refreshRequested;
    private long _registration;
    private string _stopReason = "";
    internal string OrderStatus => $"ticks {_tick}, placements {_claims}, primary {FindWindowW(Class, null) == _window}, state {_getState}, position {_getPosition}, stop {_stopReason}";
    internal TrayApp[] Snapshot()
    {
        lock (_apps) return _apps.Where(a => !a.Hidden).ToArray();
    }

    private void Run()
    {
        nint module = GetModuleHandleW(null);
        bool registered = false;
        try
        {
            if (_replacement)
            {
                if (!TrialDesktop.ConsoleAvailable() || !VacantExcept(0)) return;
            }
            else
            {
                _explorer = WindowsTaskbar.ShellTaskbar();
                // Do not take the tray from another replacement shell.
                if (_explorer == 0 || FindWindowW(Class, null) != _explorer) return;
            }
            var wc = new WindowClass { Instance = module, Procedure = Marshal.GetFunctionPointerForDelegate(_proc), Name = Class };
            if (RegisterClassW(ref wc) == 0) return;
            registered = true;
            _signal = RegisterWindowMessageW("TaskbarCreated");
            if (_signal == 0) return;
            nint hwnd = CreateWindowExW(_replacement ? 0x08000080u : 0x08000088u, Class, "", 0x80000000,
                0, 0, 0, 0, 0, 0, module, 0);
            if (hwnd == 0) return;
            _window = hwnd;
            if (SetTimer(hwnd, 1, 250, 0) == 0) return;
            _handoff.Begin(Environment.TickCount64);
            // Handover can already be in progress at creation time. Pump
            // messages while settling and report ready only on real ownership.
            Check();
            while (!_closing && GetMessageW(out var message, 0, 0, 0) > 0)
                DispatchMessageW(ref message);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { /* release to Explorer below */ }
        finally
        {
            _closing = true;
            if (_window != 0) DestroyWindow(_window);
            _window = 0;
            if (registered) UnregisterClassW(Class, module);
            lock (_apps) { _apps.Clear(); _last = default; }
            if (_announced)
            {
                Volatile.Write(ref _attached, 0);
                if (!_replacement || WindowsTaskbar.ShellTaskbar() != 0) Announce();
            }
            _ready.Set();
        }
    }

    private bool Claim()
    {
        _claims++;
        if (_closing || _recovering() || WindowsTaskbar.ShellTaskbar() != _explorer ||
            GetWindowThreadProcessId(_explorer, out var owner) == 0) return false;
        var first = FindWindowW(Class, null);
        if (first != _window && first != _explorer) return false;
        nint band = GetPropW(_explorer, "TaskbandHWND");
        if (band != 0 && GetWindowThreadProcessId(band, out var process) != 0 && process == owner)
            SetPropW(_window, "TaskbandHWND", band);
        // Topmost in window lookup order, never visible or focusable.
        SetWindowPos(_window, -1, 0, 0, 0, 0, 0x13);
        // The host is already topmost. On some builds this leaves its rank
        // unchanged among topmost windows. Move within that band explicitly
        // only if the previously verified Explorer window is still ahead.
        if (FindWindowW(Class, null) == _explorer && !_closing && !_recovering() &&
            WindowsTaskbar.ShellTaskbar() == _explorer)
            SetWindowPos(_window, 0, 0, 0, 0, 0, 0x13);
        return FindWindowW(Class, null) == _window;
    }

    private void Announce() => PostMessageW(0xffff, (uint)_signal, 0, 0);

    // Coalesce requests on the native host thread. A panel refresh must never
    // dispatch a shell-wide message directly, especially during recovery.
    internal void RequestRefresh()
    {
        if (Running) Interlocked.Exchange(ref _refreshRequested, 1);
    }

    private void Check()
    {
        using var cpuScope = DaybreakCpu.Measure(CpuArea.Tray);
        if (_closing || _recovering()) { _closing = true; return; }
        if (!_replacement && Volatile.Read(ref _appbarDepth) != 0) return;
        // Explorer can reassert its window order several times while it
        // processes the change to auto-hide. Recheck promptly during handoff.
        _tick++;
        long now = Environment.TickCount64;
        if (!_handoff.Due(now)) return;
        if (Interlocked.Exchange(ref _refreshRequested, 0) == 1) _handoff.Request(now);
        if (_replacement)
        {
            // Never enter the Explorer handoff path or compete for priority.
            // Locking the workstation can change the input desktop temporarily.
            if (!VacantExcept(_window)) { _stopReason = "shell returned"; _closing = true; return; }
            if (!_announced) Ready();
        }
        else if (!CheckExplorer(now)) return;
        if (_handoff.Stable(now) && !_closing && !_recovering() && FindWindowW(Class, null) == _window)
            Announce();
        lock (_apps)
        {
            if (_apps.RemoveAll(app => !Alive(app)) != 0) _revision++;
            if (_last.App is { } item && !Alive(item)) _last = default;
        }
    }

    private void Ready()
    {
        if (_closing || _recovering()) { _closing = true; return; }
        Volatile.Write(ref _attached, _window);
        _announced = true;
        Announce();
        _ready.Set();
    }

    private bool CheckExplorer(long now)
    {
        nint explorer = WindowsTaskbar.ShellTaskbar();
        if (explorer == 0 || explorer != _explorer) { _stopReason = "Explorer replaced"; _closing = true; return false; }
        nint first = FindWindowW(Class, null);
        if (!_announced || first != _window)
        {
            // Activation of Start can reorder Explorer's own window between
            // SetWindowPos and FindWindow. Allow only that specific owner a
            // bounded settling period. Never contend with a third-party shell.
            if (first != _explorer && first != _window) { _stopReason = "another tray"; _closing = true; return false; }
            if (!Claim())
            {
                var observed=FindWindowW(Class,null);
                if(_closing || _recovering() || WindowsTaskbar.ShellTaskbar()!=_explorer)
                { _stopReason="Explorer replaced or recovery requested"; _closing=true;return false; }
                if(observed!=_window)
                {
                    if(observed!=_explorer || !_handoff.Retry(now))
                    {
                        _stopReason=observed==_explorer?"Explorer retained priority":"another tray";
                        _closing=true;
                    }
                    return false;
                }
                // Explorer reordered twice during Claim. Our own window is first again.
            }
            if (!_announced) Ready();
            else _handoff.Request(now);
        }
        return !_closing;
    }

    private nint Receive(nint hwnd, uint message, nint w, nint l)
    {
        using var cpuScope = DaybreakCpu.Measure(CpuArea.Tray);
        try
        {
            if (message == Timer && w == 1) { Check(); return 0; }
            if (message == 0x218 && w == 0x12) // WM_POWERBROADCAST / PBT_APMRESUMEAUTOMATIC
            {
                _handoff.Begin(Environment.TickCount64);
                RequestRefresh();
                return 1;
            }
            if (message == 2) { _closing = true; return 0; } // WM_DESTROY
            if (message == NotifyState) return Relay(message, w, l);
            if (message != CopyData || l == 0) return DefWindowProcW(hwnd, message, w, l);
            if (_replacement && (!_announced || _closing || !VacantExcept(hwnd))) return 0;
            var data = Marshal.PtrToStructure<Copy>(l);
            if (data.Tag == 1) LastPacketSize = data.Length;
            if (data.Bytes == 0 || data.Length is <= 0 or > 4096) return 0;
            // Appbar IPC and icon geometry queries need an answer from the
            // desktop shell. No generic message forwarding or privilege changes.
            if (data.Tag == 0)
            {
                var reply = Relay(message, w, l);
                if (ShellTrial.Hosted && data.Length >= 44)
                {
                    int request = Marshal.ReadInt32(data.Bytes, 40);
                    if (request == 4) _getState = (int)reply;
                    if (request == 5) _getPosition = (int)reply;
                }
                return reply;
            }
            if (data.Tag != 1 && data.Tag != 3) return 0;
            var bytes = new byte[data.Length];
            Marshal.Copy(data.Bytes, bytes, 0, bytes.Length);
            if (data.Tag == 3) return IconPosition(bytes) ?? Relay(message, w, l);
            if (!TrayPacket.TryRead(bytes, out var packet))
            {
                if (ShellTrial.Hosted && data.Length >= 32 && GetWindowThreadProcessId(w, out uint sender) != 0 &&
                    sender == Environment.ProcessId) SampleResult = $"invalid size={TrayPacket.UInt(bytes, 8)}";
                return 0;
            }
            bool sample = ShellTrial.Hosted && packet.Tip.StartsWith("Daybreak ", StringComparison.Ordinal);
            if (sample) SampleResult = $"op={packet.Operation} flags={packet.Flags} callback={packet.Callback} tip={packet.Tip.Length} icon={packet.Icon != 0}";
            bool accepted = Apply(packet);
            if (sample) SampleResult += $" accepted={accepted}";
            if (_replacement)
            {
                // Coalesce before queueing anything on the UI thread. No
                // caller-supplied labels, message text or actions are relayed.
                if (accepted && packet.HasBalloon && Environment.TickCount64 >= _nextNotice)
                {
                    _nextNotice = Environment.TickCount64 + 5000;
                    _notify?.Invoke();
                }
                return accepted ? 1 : 0;
            }
            // Keep Explorer's copy current for an immediate hand-back. Its
            // notification area may be hidden; Daybreak renders its own icons.
            var result = Relay(message, w, l);
            return accepted ? 1 : packet.Operation == 1 ? 0 : result;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (ShellTrial.Hosted) SampleResult += $" {error.GetType().Name}";
            return 0;
        }
    }

    private nint Relay(uint message, nint w, nint l)
    {
        if (_explorer == 0 || WindowsTaskbar.ShellTaskbar() != _explorer) return 0;
        return SendMessageTimeoutW(_explorer, message, w, l, 0x22, 300, out nint result) != 0 ? result : 0;
    }

    private static bool Alive(TrayApp app) =>
        GetWindowThreadProcessId(app.Owner, out var process) == app.Thread && app.Process == process && process != 0;

    private static BitmapSource? Picture(nint handle)
    {
        if (handle == 0) return null;
        var copy = CopyIcon(handle);
        if (copy == 0) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(copy, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally { DestroyIcon(copy); }
    }

    private bool Apply(TrayPacket p)
    {
        lock (_apps)
        {
            int i = _apps.FindIndex(a => p.Guid != Guid.Empty ? a.Guid == p.Guid :
                a.Guid == Guid.Empty && a.Owner == p.Owner && a.Id == p.Id);
            var old = i < 0 ? null : _apps[i];
            nint owner = p.Owner == 0 ? old?.Owner ?? 0 : p.Owner;
            uint thread = GetWindowThreadProcessId(owner, out uint pid);
            if (thread == 0 || pid == 0 || !ProcessIdToSessionId(pid, out var session) ||
                !ProcessIdToSessionId((uint)Environment.ProcessId, out var own) || session != own) return false;
            if (old != null)
            {
                if (!Alive(old))
                {
                    _apps.RemoveAt(i);
                    _revision++;
                    old = null;
                    i = -1;
                }
                else if (pid != old.Process) return false;
            }
            if (p.Operation == 2)
            {
                if (old != null)
                {
                    if (_last.App?.Registration == old.Registration) _last = default;
                    _apps.RemoveAt(i);
                    _revision++;
                }
                return true;
            }
            if (p.Operation == 3) return true;
            if (p.Operation == 4)
            {
                if (old == null || p.Version > 4) return false;
                if (old.Version == p.Version) return true;
                _apps[i] = old with { Version = p.Version };
                _revision++;
                return true;
            }
            if (old == null && (p.Operation != 0 || _apps.Count >= 256)) return false;
            if (p.Operation == 0) old = null;
            uint callback = p.HasCallback ? p.Callback : old?.Callback ?? 0;
            if (callback != 0 && (callback < 0x400 || callback > 0xffff)) return false;
            var next = new TrayApp(owner, pid, thread, p.Owner == 0 ? old?.Id ?? p.Id : p.Id, p.Guid,
                callback, old?.Version ?? 0, p.HasTip ? p.Tip : old?.Name ?? "",
                p.HasIcon ? Picture(p.Icon) : old?.Image, p.Hidden ?? old?.Hidden ?? false)
                { Registration = old?.Registration ?? ++_registration };
            if (old == next) return true;
            if (i < 0) _apps.Add(next); else _apps[i] = next;
            _revision++;
            return true;
        }
    }

    // A freshly opened app menu can ask for the icon rectangle. Report the
    // actual clicked slot in screen pixels, including on secondary displays.
    private nint? IconPosition(byte[] bytes)
    {
        if (bytes.Length < 40) return null;
        lock (_apps)
        {
            var (app, x, y) = _last;
            if (app == null || !Alive(app) || !_apps.Any(a => a.Registration == app.Registration &&
                a.Owner == app.Owner && !a.Hidden)) return null;
            var guid = new Guid(bytes.AsSpan(24, 16));
            if (guid != Guid.Empty ? app.Guid != guid : app.Owner != (int)TrayPacket.UInt(bytes, 16) ||
                app.Id != TrayPacket.UInt(bytes, 20)) return null;
            return TrayPacket.UInt(bytes, 4) switch
            {
                1 => TrayPacket.Pack(x - 12, y - 12), 2 => TrayPacket.Pack(24, 24), _ => null
            };
        }
    }

    internal bool Invoke(TrayApp item, int x, int y, bool menu, bool twice = false, bool keyboard = false)
    {
        lock (_apps)
        {
            if (!Running || _recovering() || item.Hidden || item.Callback < 0x400 || !Alive(item)) return false;
            if (_replacement && (!TrialDesktop.Active(TrialDesktop.Home) || !VacantExcept(_window))) return false;
            var current = _apps.Find(a => a.Registration == item.Registration);
            if (current == null || current.Hidden || item.Owner != current.Owner || item.Id != current.Id ||
                item.Process != current.Process || item.Thread != current.Thread || item.Callback != current.Callback ||
                item.Version != current.Version) return false;
            _last = (item, x, y);
            AllowSetForegroundWindow(item.Process);
            bool Send(int code)
            {
                var (w, l) = TrayPacket.CallbackArgs(item.Version, item.Id, code, x, y);
                return PostMessageW(item.Owner, item.Callback, w, l);
            }
            if (menu) return item.Version == 4 ? Send(0x7b) : Send(0x204) && Send(0x205);
            if (keyboard && item.Version == 4) return Send(0x401); // NIN_KEYSELECT
            if (!Send(twice ? 0x203 : 0x201) || !Send(0x202)) return false;
            return item.Version != 4 || twice || Send(0x400);
        }
    }

    public void Dispose()
    {
        _closing = true;
        if (_window != 0) PostMessageW(_window, 0, 0, 0);
        if (_thread.Join(1500)) _ready.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public nint Procedure;
        public int ExtraClass, ExtraWindow;
        public nint Instance, Icon, Cursor, Brush;
        public string? Menu, Name;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public nint Window; public uint Msg; public nint W, L; public uint Time; public int X, Y; public uint Private; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Copy { public nuint Tag; public int Length; public nint Bytes; }
    private delegate nint WindowProc(nint hwnd, uint msg, nint w, nint l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassW(ref WindowClass wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClassW(string name, nint instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(uint ex, string cls,
        string name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowW(string cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint FindWindowExW(nint parent, nint after, string cls, string? title);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetPropW(nint window, string key);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetPropW(nint window, string key, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessageW(string message);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Message msg, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Message msg);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint order, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern nint SetTimer(nint hwnd, nint id, uint ms, nint proc);
    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32.dll")] private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint w, nint l, uint flags, uint ms, out nint result);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint pid);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern nint CopyIcon(nint icon);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
}
