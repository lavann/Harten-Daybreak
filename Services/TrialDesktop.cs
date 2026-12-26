using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Daybreak;

// Only the disposable lab path uses a second Win32 desktop. Never change
// Winlogon, Explorer, the taskbar or any desktop access control list.
internal static class TrialDesktop
{
    internal const string Home = "Default";
    private const uint ReadSwitch = 0x101; // DESKTOP_READOBJECTS | DESKTOP_SWITCHDESKTOP
    private const uint TrialAccess = ReadSwitch | 2 | 4 | 0x40 | 0x80;

    internal sealed class Desktop : SafeHandleZeroOrMinusOneIsInvalid
    {
        public Desktop() : base(true) { }
        protected override bool ReleaseHandle() => CloseDesktop(handle);
    }

    private static string Name(nint handle)
    {
        var name = new StringBuilder(256);
        return handle != 0 && GetUserObjectInformationW(handle, 2, name, name.Capacity * 2, out _)
            ? name.ToString() : "";
    }

    internal static bool On(string name) =>
        Name(GetProcessWindowStation()).Equals("WinSta0", StringComparison.OrdinalIgnoreCase) &&
        Name(GetThreadDesktop(GetCurrentThreadId())).Equals(name, StringComparison.OrdinalIgnoreCase);

    internal static string Input()
    {
        using var input = OpenInputDesktop(0, false, 1);
        return input.IsInvalid ? "" : Name(input.DangerousGetHandle());
    }

    internal static bool Active(string name) => name.Equals(Input(), StringComparison.OrdinalIgnoreCase);

    internal static bool ConsoleAvailable()
    {
        using var self = Process.GetCurrentProcess();
        if (self.SessionId == 0 || !On(Home) || !Active(Home)) return false;
        if (!WTSQuerySessionInformationW(0, self.SessionId, 8, out nint state, out int length)) return false;
        try { return length >= 4 && Marshal.ReadInt32(state) == 0; } // WTSActive
        finally { WTSFreeMemory(state); }
    }

    internal static nint Explorer()
    {
        var window = GetShellWindow();
        if (window == 0 || GetWindowThreadProcessId(window, out int pid) == 0 || pid <= 0) return 0;
        using var shell = Process.GetProcessById(pid);
        using var self = Process.GetCurrentProcess();
        string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        return shell.SessionId == self.SessionId && string.Equals(shell.MainModule?.FileName, expected,
            StringComparison.OrdinalIgnoreCase) ? window : 0;
    }

    internal static bool OwnSurface(string name, nint hwnd) =>
        On(name) && hwnd != 0 && IsWindowVisible(hwnd) &&
        GetWindowThreadProcessId(hwnd, out int pid) == GetCurrentThreadId() && pid == Environment.ProcessId &&
        FindWindowW("Shell_TrayWnd", null) == 0;

    internal static bool AppSurface(string name, nint hwnd, int processId)
    {
        if (hwnd == 0 || processId <= 0 || processId == Environment.ProcessId || !IsWindowVisible(hwnd)) return false;
        uint thread = GetWindowThreadProcessId(hwnd, out int pid);
        return thread != 0 && pid == processId &&
            Name(GetThreadDesktop(thread)).Equals(name, StringComparison.OrdinalIgnoreCase) &&
            On(name) && FindWindowW("Shell_TrayWnd", null) == 0;
    }

    // The hosted VM can take several dispatcher turns to finish a desktop
    // transition. Require the intended surface to own an actual input point.
    internal static int SurfaceStatus(string name, nint hwnd, int? appPid = null)
    {
        if (!Active(name)) return 1;
        if (appPid.HasValue ? !AppSurface(name, hwnd, appPid.Value) : !OwnSurface(name, hwnd)) return 2;
        if (IsIconic(hwnd)) return 3;
        if (!GetWindowRect(hwnd, out var area)) return 4;
        int left = Math.Max(0, area.Left), top = Math.Max(0, area.Top);
        int right = Math.Min(GetSystemMetrics(0), area.Right), bottom = Math.Min(GetSystemMetrics(1), area.Bottom);
        if (right - left < 64 || bottom - top < 64) return 5;
        if (DwmGetWindowAttribute(hwnd, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return 6;
        var point = new Point { X = left + (right - left) / 2, Y = top + (bottom - top) / 2 };
        return GetAncestor(WindowFromPoint(point), 2) == hwnd ? 0 : 7;
    }

    internal static Desktop OpenHome()
    {
        var home = OpenDesktopW(Home, 0, false, ReadSwitch);
        if (!home.IsInvalid) return home;
        home.Dispose();
        throw new InvalidOperationException("The Explorer desktop is unavailable.");
    }

    internal static Desktop Create(string name)
    {
        // Keep the supervisor on Default, even where the creator thread gets
        // assigned to the new desktop. Never transfer its handles by inheritance.
        Desktop? result = null;
        int error = 0;
        var creator = new Thread(() =>
        {
            result = CreateDesktopW(name, 0, 0, 0, TrialAccess, 0);
            error = Marshal.GetLastPInvokeError();
        });
        creator.Start();
        creator.Join();
        if (result is { IsInvalid: false }) return result;
        result?.Dispose();
        throw new Win32Exception(error);
    }

    internal static bool Enter(Desktop trial, string name, nint original, out bool switched)
    {
        switched = false;
        if (original == 0 || Explorer() != original || !ConsoleAvailable()) return false;
        switched = SwitchDesktop(trial);
        if (!switched) return false;
        for (int i = 0; i < 40; i++)
        {
            if (Active(name)) return true;
            Thread.Sleep(25);
        }
        return false;
    }

    internal static bool Return(Desktop home, string name, bool automatic, out bool switched)
    {
        switched = false;
        // A lock screen, UAC prompt or another desktop is never ours to switch.
        // Keep the recovery handle while the user is away from this desktop.
        var wait = Stopwatch.StartNew();
        while (!automatic || wait.Elapsed.TotalSeconds < 15)
        {
            string input = Input();
            if (input.Equals(Home, StringComparison.OrdinalIgnoreCase)) return true;
            if (input.Equals(name, StringComparison.OrdinalIgnoreCase)) switched |= SwitchDesktop(home);
            Thread.Sleep(100);
        }
        return Active(Home);
    }

    internal static Process StartWorker(string name, string id, string scenario)
    {
        // Fixed child executable and closed set of arguments. No shell, path
        // search, user command, profile file or command interpreter involved.
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Run the packaged EXE.");
        if (Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Use the Daybreak EXE for this trial.");
        var startup = new Startup { Size = Marshal.SizeOf<Startup>(), DesktopName = @"WinSta0\" + name };
        var command = new StringBuilder($"\"{exe}\" --shell-display {id} {Environment.ProcessId} {scenario}");
        if (!CreateProcessW(exe, command, 0, 0, false, 0, 0, Path.GetDirectoryName(exe)!, ref startup, out var info))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var worker = Process.GetProcessById(info.Pid);
            _ = worker.SafeHandle;
            return worker;
        }
        finally { CloseHandle(info.Thread); CloseHandle(info.Process); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Startup
    {
        public int Size;
        public nint Reserved;
        public string DesktopName;
        public nint Title;
        public int X, Y, XSize, YSize, XCount, YCount, Fill, Flags;
        public ushort Show, ReservedLength;
        public nint ReservedBytes, In, Out, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Created
    {
        public nint Process, Thread;
        public int Pid, Tid;
    }

    [DllImport("user32.dll")] private static extern nint GetProcessWindowStation();
    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint thread);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetUserObjectInformationW(nint handle, int key, StringBuilder value, int size, out int needed);
    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern bool WTSQuerySessionInformationW(nint server, int session, int type, out nint value, out int size);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(nint memory);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Bounds area);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint key, out int value, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint FindWindowW(string kind, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern Desktop CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern Desktop OpenDesktopW(string name, uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern Desktop OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll")] private static extern bool SwitchDesktop(Desktop desktop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateProcessW(string application, StringBuilder command, nint processSecurity,
        nint threadSecurity, bool inherit, uint flags, nint environment, string directory,
        ref Startup startup, out Created created);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
}
