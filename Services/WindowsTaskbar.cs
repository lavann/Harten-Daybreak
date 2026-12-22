using System;
using System.Runtime.InteropServices;

namespace Daybreak;

internal sealed class WindowsTaskbar : ITaskbarState
{
    private const uint GetState = 0x04, GetTaskbarPos = 0x05, SetState = 0x0A;
    private const nuint AutoHide = 0x01;

    public TaskbarEdge Edge => TryRead(out var data, out _) && data.Edge <= 3
        ? (TaskbarEdge)data.Edge : TaskbarEdge.Unknown;

    public bool? ReadAutoHide() =>
        TryRead(out _, out var state) ? (state & AutoHide) != 0 : null;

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

    private static nint ShellTaskbar()
    {
        nint shell = GetShellWindow();
        nint tray = FindWindowW("Shell_TrayWnd", null);
        if (shell == 0 || tray == 0 || GetWindowThreadProcessId(shell, out uint owner) == 0 ||
            GetWindowThreadProcessId(tray, out uint process) == 0 || owner != process) return 0;
        return tray;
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
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint FindWindowW(string className, string? windowName);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
}
