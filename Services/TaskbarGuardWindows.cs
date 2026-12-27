using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Daybreak;

internal sealed class TaskbarGuardWindows(TaskbarGuardLink link, int parent)
{
    private const uint HotkeyMessage = 0x0312;
    private const int Rescue = 0x4447;
    private int _explorerPid;

    internal static bool Arm() => RegisterHotKey(0, Rescue, 0x4007, 0x7a); // Ctrl+Alt+Shift+F11
    internal static void Disarm() => UnregisterHotKey(0, Rescue);

    // Explorer may synchronously notify the owning UI of an appbar change
    // during guard startup or release. Dispatch only sent messages while the
    // parent waits, leaving user input and posted commands in their queues.
    internal static void ServiceRequests() => PeekMessageW(out _, 0, 0, 0, 0x00400000); // PM_QS_SENDMESSAGE

    internal static bool IsParent(int pid)
    {
        using var snapshot = CreateToolhelp32Snapshot(2, 0); // TH32CS_SNAPPROCESS
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (snapshot.IsInvalid || !Process32FirstW(snapshot, ref entry)) return false;
        do
        {
            if (entry.Process == Environment.ProcessId) return entry.Parent == pid;
        } while (Process32NextW(snapshot, ref entry));
        return false;
    }

    internal static bool Emergency()
    {
        while (PeekMessageW(out var msg, 0, HotkeyMessage, HotkeyMessage, 1))
            if (msg.Message == 0x12 || msg.WParam == Rescue) return true;
        return false;
    }

    internal static void NotifyClients()
    {
        uint message = RegisterWindowMessageW("TaskbarCreated");
        if (message != 0) PostMessageW(0xffff, message, 0, 0);
    }

    private bool Verified(nint tray)
    {
        if (tray == 0 || GetWindowThreadProcessId(tray, out int pid) == 0 || pid <= 0) return false;
        if (pid == _explorerPid) return true;
        using var shell = Process.GetProcessById(pid);
        using var self = Process.GetCurrentProcess();
        string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        if (shell.SessionId != self.SessionId || !string.Equals(shell.MainModule?.FileName, exe,
            StringComparison.OrdinalIgnoreCase)) return false;
        _explorerPid = pid;
        return true;
    }

    // Require the primary display to have a working replacement. A missed
    // extra bar only excludes that display. Never use another process's HWND
    // as evidence that a Daybreak bar is present.
    private HashSet<nint> Covered()
    {
        var covered = new HashSet<nint>();
        nint[] bars = link.ReadBars();
        for (int i = 0; i < bars.Length; i++)
        {
            nint bar = bars[i];
            nint monitor = MonitorFromWindow(bar, 0);
            var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (monitor == 0 || !GetMonitorInfoW(monitor, ref info) ||
                ((info.Flags & 1) != 0) != (i == 0) ||
                GetWindowThreadProcessId(bar, out int pid) == 0 || pid != parent ||
                !IsWindowVisible(bar) || IsIconic(bar) ||
                !UsableBar(bar, info.Screen) ||
                (DwmGetWindowAttribute(bar, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0))
            {
                if (i == 0) return [];
                continue;
            }
            covered.Add(monitor);
        }
        return covered;
    }

    private static bool UsableBar(nint bar, Rect screen)
    {
        // A reveal can land between reading the rectangle and the marker.
        // Re-read once, never accept dimensions from different samples.
        for (int sample = 0; sample < 2; sample++)
        {
            if (!GetWindowRect(bar, out var area) ||
                Math.Min(area.Right, screen.Right) - Math.Max(area.Left, screen.Left) < 120) return false;
            int visible = Math.Min(area.Bottom, screen.Bottom) - Math.Max(area.Top, screen.Top);
            if (TaskbarGuardLink.VisibleHeight(area.Bottom - area.Top,
                GetPropW(bar, TaskbarGuardLink.GripProperty), visible)) return true;
        }
        return false;
    }

    internal bool Available()
    {
        nint main = WindowsTaskbar.ShellTaskbar();
        return Verified(main) && IsWindowVisible(main) && Covered().Count > 0;
    }

    // Explorer can re-show the bar on hover and can recreate its HWND. Only
    // act on windows enumerated under the current shell process each time.
    internal bool Reconcile()
    {
        var displays = Covered();
        nint primary = WindowsTaskbar.ShellTaskbar();
        if (displays.Count == 0 || !Verified(primary)) return false;
        var desired = new HashSet<nint> { primary };
        foreach (nint extra in WindowsTaskbar.ShellBars(true))
            if (displays.Contains(MonitorFromWindow(extra, 2))) desired.Add(extra);
        if (desired.Count > TaskbarGuardLink.MaxDisplays) return false;

        for (int i = 0; i < TaskbarGuardLink.MaxDisplays; i++)
        {
            nint tray = link.At(i);
            if (tray == 0) continue;
            if (desired.Remove(tray))
            {
                if (!Hide(tray)) return false;
            }
            else
            {
                if (!Show(tray)) return false;
                link.Track(i, 0);
            }
        }
        int slot = 0;
        foreach (nint tray in desired)
        {
            if (!IsWindowVisible(tray))
            {
                if (tray == primary) return false;
                continue;
            }
            while (slot < TaskbarGuardLink.MaxDisplays && link.At(slot) != 0) slot++;
            if (slot == TaskbarGuardLink.MaxDisplays) return false;
            link.Track(slot++, tray);
            if (!Hide(tray)) return false;
        }
        return true;
    }

    private static bool Hide(nint tray)
    {
        if (!IsWindowVisible(tray)) return true;
        if (!ShowWindowAsync(tray, 0)) return false;
        for (int n = 0; n < 25 && IsWindowVisible(tray); n++) Thread.Sleep(10);
        return !IsWindowVisible(tray);
    }

    private bool Show(nint tray)
    {
        if (tray == 0 || IsWindowVisible(tray)) return true;
        if (tray != WindowsTaskbar.ShellTaskbar() && !WindowsTaskbar.ShellBars(true).Contains(tray)) return true;
        if (!Verified(tray)) return false;
        ShowWindowAsync(tray, 4); // SW_SHOWNOACTIVATE
        for (int n = 0; n < 25 && !IsWindowVisible(tray); n++) Thread.Sleep(10);
        return IsWindowVisible(tray);
    }

    internal bool Restore()
    {
        bool success = true;
        for (int i = 0; i < TaskbarGuardLink.MaxDisplays; i++)
            if (!Show(link.At(i))) success = false;
        return success;
    }

    internal bool TrayStillAttached()
    {
        nint after = 0;
        for (int i = 0; i < 32; i++)
        {
            after = FindWindowExW(0, after, "Shell_TrayWnd", null);
            if (after == 0) return false;
            if (GetWindowThreadProcessId(after, out int pid) != 0 && pid == parent) return true;
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        internal uint Size, Usage, Process;
        internal nuint DefaultHeap;
        internal uint Module, Threads, Parent;
        internal int Priority;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Name;
    }
    [DllImport("kernel32.dll")] private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint process);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { internal uint Size; internal Rect Screen, Work; internal uint Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct Msg
    {
        internal nint Window;
        internal uint Message;
        internal nint WParam, LParam;
        internal uint Time;
        internal int X, Y;
        internal uint Private;
    }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect bounds);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetPropW(nint hwnd, string name);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint FindWindowExW(nint parent, nint after, string kind, string? title);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int key, out int value, int size);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool PeekMessageW(out Msg msg, nint hwnd, uint first, uint last, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool PostMessageW(nint hwnd, uint message, nint w, nint l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterWindowMessageW(string name);
}
