using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace Daybreak;

// WinSta0\Default without Explorer has no virtual-desktop service. Keep the
// existing visibility, process, session and popup checks and explicitly verify
// the native desktop instead. The host also checks its live shell lease.
internal static partial class WorkspaceWindows
{
    internal static IReadOnlyList<LiveWindow> CaptureInstalled(bool privacy) =>
        Capture(readTitle: !privacy, switching: true, independent: true);

    private static bool OnShellDesktop(nint hwnd)
    {
        uint thread = GetWindowThreadProcessId(hwnd, out _);
        nint desktop = thread == 0 ? 0 : GetThreadDesktop(thread);
        if (desktop == 0) return false;
        var name = new StringBuilder(64);
        return GetUserObjectInformationW(desktop, 2, name, name.Capacity * 2, out _) &&
            name.ToString().Equals("Default", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool CanSwitchInstalled(LiveWindow window)
    {
        try
        {
            return window.ProcessStarted > 0 && !string.IsNullOrEmpty(window.ImagePath) &&
                StillMatches(window, switching: true, independent: true);
        }
        catch (Exception ex) when (Unavailable(ex)) { return false; }
    }

    internal static bool CanArrangeInstalled(LiveWindow window) => CanArrange(window, independent: true);

    internal static Task<bool> ActivateInstalledAsync(LiveWindow window, Func<bool> stillRunning) =>
        ActivateAsync(window, stillRunning);

    internal static bool MinimiseInstalled(LiveWindow window) => CanArrangeInstalled(window) &&
        (IsIconic(window.Handle) || ShowWindowAsync(window.Handle, 6)); // SW_MINIMIZE

    // Ask the app to close normally so it can present its own save/cancel
    // prompt. No timeout, process termination or cross-privilege retry.
    internal static bool RequestClose(LiveWindow window)=>CanArrange(window) &&
        PostMessageW(window.Handle,0x0010,0,0);

    internal static bool RequestCloseInstalled(LiveWindow window) => CanArrangeInstalled(window) &&
        PostMessageW(window.Handle, 0x0010, 0, 0); // WM_CLOSE

    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetUserObjectInformationW(nint handle, int index, StringBuilder text, int bytes, out int needed);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);
}
