using Microsoft.Win32.SafeHandles;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Daybreak;

// Windows' accessibility keyboard intentionally uses WS_EX_NOACTIVATE. It
// needs its own control so typing stays with the user's application.
internal static class OnScreenKeyboard
{
    private const string WindowClass = "OSKMainClass";
    private const int ShowWithoutActivation = 4; // SW_SHOWNOACTIVATE
    private static string Executable => Path.Combine(Environment.SystemDirectory, "osk.exe");

    internal readonly record struct Surface(nint Handle, uint Pid, bool Visible, bool Minimized)
    {
        internal bool Showing => Handle != 0 && Pid != 0 && Visible && !Minimized;
    }

    internal static bool IsVisible() => Read() is { Showing: true };

    // True means visible or a request accepted by Windows. The indicator must
    // always use IsVisible(), since a restore or a new launch is asynchronous.
    internal static bool Show() => ShowCore(Read, h => ShowWindowAsync(h, ShowWithoutActivation), Launch);

    internal static bool ShowCore(Func<Surface?> read, Func<nint, bool> restore, Func<bool> launch)
    {
        try
        {
            if (read() is not { } first) return false;
            if (first.Showing) return true;
            if (first.Handle == 0) return launch();
            // Recheck ownership immediately before the window request. A closed
            // or replaced window is never an instruction to target another app.
            if (read() is not { } verified) return false;
            if (verified.Showing) return true;
            if (verified.Handle != first.Handle || verified.Pid != first.Pid || verified.Pid == 0) return false;
            if (restore(verified.Handle)) return true;

            // UIAccess may reject a request from an ordinary process. Ask
            // Windows to open its own keyboard once, without raising privileges.
            if (read() is not { } current) return false;
            return current.Showing ||
                (current.Handle == first.Handle && current.Pid == first.Pid && launch());
        }
        catch (Exception e) when (Unavailable(e)) { return false; }
    }

    internal static ProcessStartInfo StartInfo() => new(Executable)
    {
        WorkingDirectory = Environment.SystemDirectory, UseShellExecute = true, Verb = "open"
    };

    private static bool Launch()
    {
        var start = StartInfo();
        if (!Path.IsPathFullyQualified(start.FileName) || !File.Exists(start.FileName)) return false;
        using var request = Process.Start(start);
        return true; // Shell activation may reuse the existing process.
    }

    internal static bool SystemImage(string? image) =>
        string.Equals(image, Executable, StringComparison.OrdinalIgnoreCase);

    // Null means unverifiable. An absent window is distinct from an access failure.
    private static Surface? Read()
    {
        try
        {
            nint hwnd = FindWindowW(WindowClass, null);
            if (hwnd == 0) return default(Surface);
            uint thread = GetWindowThreadProcessId(hwnd, out uint pid);
            if (thread == 0 || pid == 0) return null;
            using var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (process.IsInvalid) return null;
            var image = new StringBuilder(512);
            int size = image.Capacity;
            if (!QueryFullProcessImageNameW(process, 0, image, ref size) || !SystemImage(image.ToString()) ||
                DwmGetWindowAttribute(hwnd, 14, out uint cloaked, sizeof(uint)) != 0 || cloaked != 0) return null;
            var surface = new Surface(hwnd, pid, IsWindowVisible(hwnd), IsIconic(hwnd));
            return GetWindowThreadProcessId(hwnd, out uint owner) == thread && owner == pid ? surface : null;
        }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }

    private static bool Unavailable(Exception e) => e is Win32Exception or InvalidOperationException or IOException or
        UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException or
        EntryPointNotFoundException or DllNotFoundException;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint FindWindowW(string className, string? windowName);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out uint value, int size);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref int size);
}
