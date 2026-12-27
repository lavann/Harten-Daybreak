using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Daybreak;

// Owned by the isolated worker's dispatcher. No polling of the user's normal
// desktop or process list. Only the exact process launched for each slot can
// supply its window. A brokered launch can never become an activation target.
internal sealed class TrialApps : IDisposable
{
    private sealed class Instance(Process process)
    {
        internal readonly Process Process = process;
        internal nint Window;
        internal TrialAppState State = TrialAppState.Starting;
        internal long Started = Environment.TickCount64;
        internal long Closing;
        internal bool Warned;
    }

    private readonly Dictionary<string, Instance> _running = new(StringComparer.Ordinal);
    private readonly TrialJob _job;
    private readonly string _desktop;
    private bool _stopped;
    internal event Action? Changed;
    internal event Action<string>? Notice;
    internal IReadOnlyList<TrialApp> Catalogue { get; }
    internal int Failure { get; private set; }
    internal int Count => _running.Count;

    internal TrialApps(string id)
    {
        _desktop = ShellTrial.DesktopName(id);
        if (!TrialDesktop.On(_desktop)) throw new InvalidOperationException("Expected the trial desktop.");
        bool server = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion",
            "InstallationType", null) is "Server";
        Catalogue = TrialApp.Available(Environment.SystemDirectory, server, File.Exists);
        _job = TrialJob.Open(id);
    }

    internal TrialAppState State(string key) => _running.GetValueOrDefault(key)?.State ?? TrialAppState.Closed;

    private bool Live(Instance app) => !_stopped && _job.Contains(app.Process) &&
        TrialDesktop.AppSurface(_desktop, app.Window, app.Process.Id);

    private bool CanAct(Instance app) => Live(app) && TrialDesktop.Active(_desktop);

    // Only the registered main window of a live job member can appear in
    // the picker. No desktop-wide enumeration or window title reads.
    internal IReadOnlyList<(string Key, string Name, nint Handle, int Pid)> Arrangeable()
    {
        var result = new List<(string, string, nint, int)>();
        foreach (var entry in Catalogue)
        {
            if (!_running.TryGetValue(entry.Key, out var app)) continue;
            int pid = app.Process.Id;
            if (CanArrange(entry.Key, app.Window, pid))
                result.Add((entry.Key, entry.Name, app.Window, pid));
        }
        return result;
    }

    internal bool CanArrange(string key, nint handle, int pid) =>
        !_stopped && handle != 0 && pid > 0 && _running.TryGetValue(key, out var app) &&
        app.Window == handle && app.Process.Id == pid && app.Closing == 0 &&
        CanAct(app) && IsWindowEnabled(handle) && !IsHungAppWindow(handle);

    internal void Open(string key)
    {
        if (_stopped || !TrialDesktop.Active(_desktop)) return;
        var entry = Catalogue.FirstOrDefault(item => item.Key == key);
        if (entry == null) return;
        Poll();
        if (_running.TryGetValue(key, out var current))
        {
            if (current.State == TrialAppState.Closing || !CanAct(current)) return;
            BringForward(current);
            return;
        }
        try
        {
            var child = new Instance(_job.Start(_desktop, entry));
            _running.Add(key, child);
            Changed?.Invoke();
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Failure = e is Win32Exception native ? 10000 + native.NativeErrorCode : 9100;
            Notice?.Invoke($"Couldn’t start {entry.Name} on this desktop.");
        }
    }

    // A picker row represents one already-open job window. If that
    // process exited, never turn the selection into an implicit relaunch.
    internal void ActivateExisting(string key, nint handle, int pid)
    {
        if (CanArrange(key,handle,pid)) BringForward(_running[key]);
    }

    private void BringForward(Instance app)
    {
        if (!CanAct(app)) return;
        if (IsIconic(app.Window)) ShowWindowAsync(app.Window, 9); // SW_RESTORE
        nint popup = GetLastActivePopup(app.Window);
        nint target = TrialDesktop.AppSurface(_desktop, popup, app.Process.Id) ? popup : app.Window;
        if (!SetForegroundWindow(target) && GetForegroundWindow() != target)
            Notice?.Invoke("Windows declined focus. Select the app in the dock to try again.");
    }

    internal void Minimise(string key)
    {
        if (_running.TryGetValue(key, out var app) && CanAct(app) && !IsIconic(app.Window))
            ShowWindowAsync(app.Window, 6); // SW_MINIMIZE
    }

    internal void MinimiseAll()
    {
        foreach (var key in _running.Keys) Minimise(key);
    }

    internal void Close(string key)
    {
        if (!_running.TryGetValue(key, out var app) || app.Closing != 0 || !CanAct(app)) return;
        // A regular close honours the application's own confirmation dialogs.
        if (!PostMessageW(app.Window, 0x0010, 0, 0)) return;
        app.Closing = Environment.TickCount64;
        Poll();
    }

    private nint FindWindow(Instance app)
    {
        nint result = 0;
        EnumWindows((hwnd, _) =>
        {
            if (!TrialDesktop.AppSurface(_desktop, hwnd, app.Process.Id)) return true;
            nint owner = GetWindow(hwnd, 4); // GW_OWNER. Ignore dialogs with a visible parent.
            if (owner != 0 && TrialDesktop.AppSurface(_desktop, owner, app.Process.Id)) return true;
            result = hwnd;
            return false;
        }, 0);
        return result;
    }

    // Place new windows within the shell once. Never change the work area,
    // the user's saved desktop, or the position of another process's window.
    private static void Place(nint hwnd, string key)
    {
        if (IsIconic(hwnd) || !GetWindowRect(hwnd, out var box)) return;
        double scale = Math.Max(1, GetDpiForWindow(hwnd) / 96d);
        int margin = (int)(12 * scale);
        int top = (int)(64 * scale);
        int width = Math.Max(1, GetSystemMetrics(0) - 2 * margin);
        int height = Math.Max(1, GetSystemMetrics(1) - top - (int)(110 * scale));
        int w = Math.Clamp(box.Right - box.Left, 1, width);
        int h = Math.Clamp(box.Bottom - box.Top, 1, height);
        if (key == "notepad")
        {
            w = Math.Min(width, (int)(600 * scale));
            h = Math.Min(height, (int)(420 * scale));
        }
        double across = key == "notepad" ? .12 : key == "charmap" ? .9 : .5;
        SetWindowPos(hwnd, 0, margin + (int)((width - w) * across), top + (height - h) / 2,
            w, h, 0x4014); // SWP_ASYNCWINDOWPOS | SWP_NOACTIVATE | SWP_NOZORDER
    }

    internal void Poll()
    {
        if (_stopped || _running.Count == 0 || !TrialDesktop.Active(_desktop)) return;
        bool changed = false;
        foreach (var (key, app) in _running.ToArray())
        {
            if (app.Process.HasExited)
            {
                if (app.State == TrialAppState.Starting)
                {
                    Failure = 9101;
                    Notice?.Invoke("This application didn’t open on the trial desktop.");
                }
                _running.Remove(key);
                app.Process.Dispose();
                changed = true;
                continue;
            }
            if (!Live(app))
            {
                app.Window = FindWindow(app);
                if (Live(app))
                {
                    Place(app.Window, key);
                    BringForward(app);
                }
                else if (!app.Warned && Environment.TickCount64 - app.Started > 8000)
                {
                    app.Warned = true;
                    Failure = 9102;
                    Notice?.Invoke("No window appeared. Return to Explorer to end the trial.");
                }
            }
            if (app.Closing != 0 && Environment.TickCount64 - app.Closing > 1500) app.Closing = 0;
            bool visible = Live(app);
            var state = TrialApp.Status(visible, visible && IsIconic(app.Window),
                visible && GetForegroundWindow() == app.Window, app.Closing != 0);
            if (state == app.State) continue;
            app.State = state;
            changed = true;
        }
        if (changed) Changed?.Invoke();
    }

    // VM assertions use native ownership, job membership and a hit test, not
    // the indication drawn on the dock.
    internal int ProcessId(string key) => _running.TryGetValue(key, out var app) ? app.Process.Id : 0;
    internal bool CheckMaximised(string key, bool request = false)
    {
        if (!ShellTrial.Hosted || !_running.TryGetValue(key, out var app) || !CanAct(app)) return false;
        if (request) ShowWindowAsync(app.Window, 3); // SW_MAXIMIZE
        return IsZoomed(app.Window);
    }

    [DllImport("user32.dll")] private static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(nint window);
    internal int Check(string key, bool minimised = false)
    {
        if (!_running.TryGetValue(key, out var app) || !CanAct(app)) return 2;
        if (minimised) return IsIconic(app.Window) ? 0 : 3;
        int status = TrialDesktop.SurfaceStatus(_desktop, app.Window, app.Process.Id);
        return status == 0 && GetForegroundWindow() != app.Window ? 8 : status;
    }

    public void Dispose()
    {
        _stopped = true;
        foreach (var app in _running.Values) app.Process.Dispose();
        _running.Clear();
        _job.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    private delegate bool WindowCallback(nint window, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint data);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern nint GetLastActivePopup(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Bounds bounds);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool PostMessageW(nint window, uint message, nint w, nint l);
}
