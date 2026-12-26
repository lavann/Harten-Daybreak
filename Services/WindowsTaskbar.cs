using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Daybreak;

internal sealed class WindowsTaskbar : ITaskbarState
{
    private const uint GetState = 0x04, GetTaskbarPos = 0x05, SetState = 0x0A;
    private const nuint AutoHide = 0x01;

    public TaskbarEdge Edge => TryRead(out var data, out _) && data.Edge <= 3
        ? (TaskbarEdge)data.Edge : TaskbarEdge.Unknown;

    public bool? ReadAutoHide()
    {
        // A hidden notification area can return no ABM_GETTASKBARPOS geometry.
        // An explicit ABS_AUTOHIDE bit is still authoritative. For a zero
        // response require the usual geometry and owner checks before treating
        // it as an instruction to change Windows.
        nint tray = OperatingSystem.IsWindows() ? ShellTaskbar() : 0;
        if (tray == 0) return null;
        if (!IsWindowVisible(tray))
        {
            var data = new AppBarData { Size = (uint)Marshal.SizeOf<AppBarData>(), Window = tray };
            if ((SHAppBarMessage(GetState, ref data) & AutoHide) != 0 && ShellTaskbar() == tray) return true;
        }
        return TryRead(out _, out var state) ? (state & AutoHide) != 0 : null;
    }

    public bool SetAutoHide(bool enabled)
    {
        if (!TryRead(out var data, out var state)) return false;
        if (((state & AutoHide) != 0) == enabled) return true;

        // Change only ABS_AUTOHIDE. ABM_SETSTATE always reports success, so
        // verify against a fresh shell query rather than trusting its return.
        data.Param = (nint)(enabled ? state | AutoHide : state & ~AutoHide);
        SHAppBarMessage(SetState, ref data);
        return ReadAutoHide() == enabled;
    }

    private static bool TryRead(out AppBarData data, out nuint state)
    {
        data = new AppBarData { Size = (uint)Marshal.SizeOf<AppBarData>() };
        state = 0;
        if (!OperatingSystem.IsWindows()) return false;

        // Zero is also a valid ABM_GETSTATE response. Confirm the shell owns
        // this taskbar and can report its position, even when it is hidden.
        nint tray = ShellTaskbar();
        if (tray == 0) return false;
        data.Window = tray;
        if (SHAppBarMessage(GetTaskbarPos, ref data) == 0 ||
            data.Right <= data.Left || data.Bottom <= data.Top) return false;
        state = SHAppBarMessage(GetState, ref data);
        return data.Window == tray && ShellTaskbar() == tray;
    }

    // In Daybreak-only mode more than one window can have this class.
    // SHAppBarMessage must reference the window belonging to the real shell.
    internal static nint ShellTaskbar()
    {
        foreach (nint window in ShellBars(false)) return window;
        return 0;
    }

    internal static IEnumerable<nint> ShellBars(bool secondary)
    {
        nint shell = GetShellWindow(), after = 0;
        if (shell == 0 || GetWindowThreadProcessId(shell, out uint owner) == 0) yield break;
        string kind = secondary ? "Shell_SecondaryTrayWnd" : "Shell_TrayWnd";
        for (int i = 0; i < 128; i++)
        {
            nint window = FindWindowExW(0, after, kind, null);
            if (window == 0 || window == after) yield break;
            after = window;
            if (GetWindowThreadProcessId(window, out uint process) != 0 && owner == process) yield return window;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public uint Size;
        public nint Window;
        public uint Callback, Edge;
        public int Left, Top, Right, Bottom;
        public nint Param;
    }

    [DllImport("shell32.dll")] private static extern nuint SHAppBarMessage(uint message, ref AppBarData data);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint FindWindowExW(nint parent, nint after, string className, string? windowName);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
}
