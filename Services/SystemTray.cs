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

    // Only explicitly chosen system shortcuts. Never take keystrokes from a message or file.
    internal static ushort[] KeysFor(string action)=>action switch
    {
        "view"=>[LeftWindows,0x09],"new"=>[LeftWindows,0x11,0x44],
        "left"=>[LeftWindows,0x11,0x25],"right"=>[LeftWindows,0x11,0x27],
        "notifications"=>[LeftWindows,0x4E],"clipboard"=>[LeftWindows,0x56],
        "snip"=>[LeftWindows,0x10,0x53],"record"=>[LeftWindows,0x10,0x52],
        "media-back"=>[0xB1],"media-play"=>[0xB3],"media-next"=>[0xB0],
        _=>[]
    };
    internal static bool Request(string action)
    {
        var keys=KeysFor(action);
        if(keys.Length==0 || !OperatingSystem.IsWindows())return false;
        foreach(int key in new[]{0x10,0x11,0x12,LeftWindows,0x5C,(int)keys[^1]})
            if((GetAsyncKeyState(key)&0x8000)!=0)return false;
        if(GetWindowThreadProcessId(GetForegroundWindow(),out var process)==0 || process!=Environment.ProcessId)return false;
        var input=new Input[keys.Length*2];
        for(int i=0;i<keys.Length;i++)
        {
            uint flags=keys[i] is 0x25 or 0x27 or LeftWindows or >=0xB0 ? 1u : 0;
            input[i]=Key(keys[i],flags);
            input[^(i+1)]=Key(keys[i],flags|KeyUp);
        }
        int size=Marshal.SizeOf<Input>();
        int count=(int)SendInput((uint)input.Length,input,size);
        if(count==input.Length)return true;
        if(count>0)
        {
            int down=Math.Min(count,input.Length-count);
            SendInput((uint)down,input[^down..],size);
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
