using System;
using System.Runtime.InteropServices;

namespace Daybreak;

// A user click on the sidebar requests the Windows tray shortcut. Explorer
// retains each app's context menu, icon ownership and overflow behaviour.
internal static class SystemTray
{
    private const ushort LeftWindows = 0x5B, B = 0x42;
    private const uint Keyboard = 1, KeyUp = 2;
    private static readonly Input[] Shortcut = [
        Key(LeftWindows), Key(B), Key(B, KeyUp), Key(LeftWindows, KeyUp)
    ];

    internal static bool Focus()
    {
        if (!OperatingSystem.IsWindows()) return false;
        // A held modifier would turn the shortcut into a different action.
        foreach (int key in new[] { 0x10, 0x11, 0x12, LeftWindows, 0x5C, B })
            if ((GetAsyncKeyState(key) & 0x8000) != 0) return false;
        if (GetWindowThreadProcessId(GetForegroundWindow(), out var process) == 0 ||
            process != Environment.ProcessId) return false;
        int size = Marshal.SizeOf<Input>();
        uint sent = SendInput((uint)Shortcut.Length, Shortcut, size);
        if (sent == Shortcut.Length) return true;
        // A partial hand-off must not leave either key down.
        if (sent > 0)
        {
            Input[] release = sent == 2 ? [Key(B, KeyUp), Key(LeftWindows, KeyUp)] : [Key(LeftWindows, KeyUp)];
            SendInput((uint)release.Length, release, size);
        }
        return false;
    }

    private static Input Key(ushort code, uint flags = 0) => new()
    {
        Type = Keyboard, Data = new InputData { Key = new KeyInput { Code = code, Flags = flags } }
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public InputData Data; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyInput Key;
        [FieldOffset(0)] public MouseInput Mouse; // Native INPUT union size on x86 and x64.
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInput { public ushort Code, Scan; public uint Flags, Time; public nuint Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, [In] Input[] inputs, int size);
}
