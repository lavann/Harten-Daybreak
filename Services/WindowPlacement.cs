using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Daybreak;

// Physical screen pixels. A normal window can be snapped, in which case its
// actual rectangle and the restore rectangle saved by Windows may differ.
internal sealed record WindowPose(WorkspaceBounds Bounds, string State, bool Resizable);

internal static class WindowPlacement
{
    // Raise only a user-selected and freshly verified target. Keep keyboard
    // focus with Arrange and retain the window's existing topmost band.
    internal static void Reveal(nint handle, Func<bool> owns)
    {
        if (owns()) SetWindowPos(handle, 0, 0, 0, 0, 0, 0x4213); // ASYNC, NOOWNERZORDER, NOACTIVATE, NOMOVE, NOSIZE
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    internal static WindowPose? Inspect(nint hwnd, Func<bool> owns) =>
        WorkspaceWindows.ObservePose(hwnd, owns, out _);

    internal static async Task<bool> ApplyAsync(nint hwnd, Func<bool> owns, WorkspaceBounds target, string state)
    {
        if (!target.Valid || state is not ("Normal" or "Minimized" or "Maximized")) return false;
        var before = WorkspaceWindows.ObservePose(hwnd, owns, out uint dpi);
        if (before == null || (!before.Resizable &&
            (target.Width != before.Bounds.Width || target.Height != before.Bounds.Height))) return false;

        if (!Matches(before, target, state) &&
            !WorkspaceWindows.RequestPose(hwnd, owns, before, target, state)) return false;

        // Native placement may be queued on another UI thread. Observe two
        // consecutive frames and keep the ownership check on our dispatcher.
        // An accepted request alone does not imply that an app accepted its size.
        int matches = 0;
        WindowPose? previous = null;
        for (int pass = 0; pass < 30; pass++)
        {
            await Task.Delay(40);
            var pose = WorkspaceWindows.ObservePose(hwnd, owns, out uint nextDpi);
            if (pose == null) return false;
            if (Matches(pose, target, state))
            {
                if (++matches == 2) return true;
            }
            else
            {
                matches = 0;
                // Some apps resize themselves during WM_DPICHANGED. Correct
                // only a settled, scaled size at our requested origin, once.
                if (dpi != 0 && nextDpi != 0 && nextDpi != dpi && pose == previous &&
                    state == "Normal" && pose.State == state && pose.Resizable &&
                    pose.Bounds.Left == target.Left && pose.Bounds.Top == target.Top)
                {
                    dpi = 0;
                    if (!WorkspaceWindows.RequestPose(hwnd, owns, pose, target, state)) return false;
                }
            }
            previous = pose;
        }
        return false;
    }

    internal static bool Matches(WindowPose pose, WorkspaceBounds target, string state) =>
        pose.State == state && pose.Bounds.Valid && target.Valid &&
        Math.Abs(pose.Bounds.Left - target.Left) <= 2 && Math.Abs(pose.Bounds.Top - target.Top) <= 2 &&
        Math.Abs(pose.Bounds.Width - target.Width) <= 2 && Math.Abs(pose.Bounds.Height - target.Height) <= 2 &&
        Math.Abs(pose.Bounds.Right - target.Right) <= 2 && Math.Abs(pose.Bounds.Bottom - target.Bottom) <= 2;
}

// Share the workspace interop and DPI scope, but accept an explicit authority
// for each kind of target (ordinary desktop, trial app or Daybreak tool).
internal static partial class WorkspaceWindows
{
    internal static WindowPose? ObservePose(nint hwnd, Func<bool> owns, out uint dpi)
    {
        dpi = 0;
        try
        {
            if (hwnd == 0 || !owns()) return null;
            using var pixels = new PixelScope();
            // The shell hides its own minimised WPF tools. Read their restore
            // geometry, but only the owning tool can make one visible again.
            bool hiddenTool = !IsWindowVisible(hwnd) && GetWindowThreadProcessId(hwnd, out uint pid) != 0 &&
                pid == Environment.ProcessId;
            if (!hiddenTool && !Movable(hwnd)) return null;
            dpi = GetDpiForWindow(hwnd);
            string state = hiddenTool || IsIconic(hwnd) ? "Minimized" : IsZoomed(hwnd) ? "Maximized" : "Normal";
            Rect bounds;
            if (state == "Normal")
            {
                if (!GetWindowRect(hwnd, out bounds)) return null;
            }
            else
            {
                var placement = new Placement { Size = (uint)Marshal.SizeOf<Placement>() };
                if (!GetWindowPlacement(hwnd, ref placement) ||
                    !Display(MonitorFromWindow(hwnd, 2), out var display)) return null;
                // Non-tool top-level windows use workspace coordinates.
                bounds = IsTool(hwnd) ? placement.Normal :
                    placement.Normal.Offset(display.InsetX, display.InsetY);
            }
            if (!bounds.Bounds.Valid) return null;
            return new WindowPose(bounds.Bounds, state, (GetWindowLongW(hwnd, -16) & 0x40000) != 0);
        }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
    }

    internal static bool RequestPose(nint hwnd, Func<bool> owns, WindowPose before, WorkspaceBounds target, string state)
    {
        try
        {
            if (hwnd == 0 || !owns()) return false;
            using var pixels = new PixelScope();
            var rect = new Rect(target.Left, target.Top, target.Right, target.Bottom);
            if (!Display(MonitorFromRect(in rect, 0), out var monitor) || !Movable(hwnd)) return false;
            if (state == "Normal" && before.State == "Normal")
            {
                // Do not raise a background window, change its topmost status,
                // or wait synchronously for another application's dispatcher.
                const uint noSize = 1, noZOrder = 4, noActivate = 16, noOwnerZOrder = 0x200, asyncPosition = 0x4000;
                return SetWindowPos(hwnd, 0, target.Left, target.Top, target.Width, target.Height,
                    noZOrder | noActivate | noOwnerZOrder | asyncPosition | (before.Resizable ? 0 : noSize));
            }

            var request = new Placement
            {
                Size = (uint)Marshal.SizeOf<Placement>(),
                Flags = 4, // WPF_ASYNCWINDOWPLACEMENT
                Show = state switch { "Maximized" => 3, "Minimized" => 7, _ => 4 },
                Min = new Point(-1, -1), Max = new Point(-1, -1),
                Normal = IsTool(hwnd) ? rect : rect.Offset(-monitor.InsetX, -monitor.InsetY)
            };
            return SetWindowPlacement(hwnd, in request);
        }
        catch (Exception ex) when (Unavailable(ex)) { return false; }
    }

    private static bool Movable(nint hwnd) => IsWindowVisible(hwnd) && IsWindowEnabled(hwnd) &&
        !IsHungAppWindow(hwnd) && (GetWindowLongW(hwnd, -16) & 0x40000000) == 0; // not WS_CHILD

    private static bool IsTool(nint hwnd) => (GetWindowLongW(hwnd, -20) & 0x80) != 0; // WS_EX_TOOLWINDOW

    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
}
