using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Daybreak;

// Coordinates crossing this boundary are physical virtual-screen pixels.
// The caller owns matching. Only LiveWindow carries a handle, caption or executable path.
internal static partial class WorkspaceWindows
{
    internal static IReadOnlyList<WorkspaceScreen> Screens() => EnumerateDisplays(workArea: true);
    internal static IReadOnlyList<WorkspaceScreen> Displays() => EnumerateDisplays(workArea: false);

    private static IReadOnlyList<WorkspaceScreen> EnumerateDisplays(bool workArea)
    {
        using var pixels = new PixelScope();
        var screens = new List<WorkspaceScreen>();
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            if (Display(monitor, out var info))
                screens.Add(workArea ? info.Screen : info.Screen with { Area = info.Monitor.Bounds });
            return true;
        }, 0);
        return screens;
    }

    internal static nint Foreground => GetForegroundWindow();

    // Only identify the desktop of a window which is actually visible here.
    // Windows owns desktop creation and switching. No shell-private interfaces.
    internal static Guid CurrentDesktop(nint hwnd)
    {
        if (hwnd==0) return Guid.Empty;
        var desktops=DesktopManager();
        if (desktops==null) return Guid.Empty;
        try
        {
            return desktops.IsWindowOnCurrentVirtualDesktop(hwnd,out int here)==0 && here!=0 &&
                desktops.GetWindowDesktopId(hwnd,out Guid desktop)==0 ? desktop : Guid.Empty;
        }
        catch(COMException) { return Guid.Empty; }
        finally { Marshal.ReleaseComObject(desktops); }
    }

    internal static IReadOnlyList<LiveWindow> Capture() => Capture(readTitle: true, switching: false);

    internal static IReadOnlyList<LiveWindow> CaptureForSwitching(bool privacy) =>
        Capture(readTitle: !privacy, switching: true);

    private static IReadOnlyList<LiveWindow> Capture(bool readTitle, bool switching, bool independent = false)
    {
        using var pixels = new PixelScope();
        var windows = new List<LiveWindow>();
        var handles = new List<nint>();
        // Keep COM calls out of the native enumeration callback.
        if (!EnumWindows((hwnd, _) => { handles.Add(hwnd); return true; }, 0))
            throw new InvalidOperationException("Windows could not enumerate the desktop.");
        var desktops = independent ? null : DesktopManager();
        if (!independent && desktops == null)
            throw new InvalidOperationException("Windows could not identify the current desktop.");
        try
        {
            // Reuse a small buffer across this scan. No process or window data
            // is cached across polls, where a handle might have been recycled.
            var buffer = new StringBuilder(512);
            foreach (nint hwnd in handles)
            {
                try
                {
                    if (Inspect(hwnd, desktops, readTitle, buffer, switching) is { } live) windows.Add(live);
                }
                catch (Exception ex) when (switching && Unavailable(ex))
                {
                    // One disappearing or inaccessible app must not hide the rest.
                }
            }
        }
        finally { if (desktops != null) Marshal.ReleaseComObject(desktops); }
        return windows;
    }

    // SW_MINIMIZE preserves the restore rectangle, including a snapped or
    // maximised window. Confirm the asynchronous request actually took effect.
    internal static async Task<bool> MinimiseAsync(LiveWindow window)
    {
        if (!CanArrange(window)) return false;
        if (IsIconic(window.Handle)) return await ActivateAsync(window);
        if (!ShowWindowAsync(window.Handle, 6)) return false;
        for (int i = 0; i < 30 && !IsIconic(window.Handle); i++) await Task.Delay(25);
        return IsIconic(window.Handle) && CanArrange(window);
    }

    // Only called on an explicit selection. Do not place, resize, or change
    // the topmost state of an already visible (possibly snapped) window.
    internal static Task<bool> ActivateAsync(LiveWindow window) => ActivateAsync(window, null);

    private static async Task<bool> ActivateAsync(LiveWindow window, Func<bool>? independent)
    {
        bool Current() => (independent == null || independent()) &&
            StillMatches(window, switching: true, independent: independent != null);
        try
        {
            nint owner = window.Handle;
            if (!Current()) return false;
            nint before = Foreground;
            if (IsIconic(owner))
            {
                const int restore = 9; // SW_RESTORE preserves the previous maximized state.
                if (!ShowWindowAsync(owner, restore))
                {
                    if (independent != null) return false;
                    // Windows can deny a normal process the right to restore Task Manager.
                    // Ask the system app to show itself, once, only for the original live selection.
                    string? command = RestoreCommand(window.ImagePath, Marshal.GetLastPInvokeError());
                    if (command == null || !StillMatches(window, switching: true) || !Responsive(window, owner) ||
                        !IsIconic(owner) || before == 0 || Foreground != before) return false;
                    using var request = Process.Start(new ProcessStartInfo(command) { UseShellExecute = true });
                }
                // A successful request is not evidence that the selected window actually came back.
                for (int i = 0; i < 60 && IsIconic(owner); i++) await Task.Delay(25);
                if (IsIconic(owner) || !Current()) return false;
            }

            nint target = ActivationTarget(window, independent != null);
            if (target == 0) return false;
            nint active = Foreground;
            if (active != target)
            {
                // A user may have switched elsewhere during the asynchronous restore.
                if (active != 0 && active != before && active != owner) return false;
                // A foreground transition can already be in flight. Observe
                // the actual foreground identity even if Windows returns false.
                _ = SetForegroundWindow(target);
            }
            // Foreground activation on another input queue can finish later.
            // Observe only. Never retry or force a denied foreground request.
            for (int i = 0; i < 12; i++)
            {
                active = Foreground;
                if (active != 0 && (active == owner || active == GetLastActivePopup(owner)) &&
                    !IsIconic(owner) && Current() &&
                    active == ActivationTarget(window, independent != null) && active == Foreground) return true;
                await Task.Delay(25);
            }
            return false;
        }
        catch (Exception ex) when (Unavailable(ex)) { return false; }
    }

    internal static string? RestoreCommand(string? imagePath, int error)
    {
        const int accessDenied = 5;
        if (error != accessDenied) return null;
        string command = Path.Combine(Environment.SystemDirectory, "Taskmgr.exe");
        return string.Equals(imagePath, command, StringComparison.OrdinalIgnoreCase) ? command : null;
    }

    private static nint ActivationTarget(LiveWindow window, bool independent)
    {
        nint owner = window.Handle;
        nint popup = GetLastActivePopup(owner);
        if (popup != 0 && popup != owner && IsWindowVisible(popup) && !IsIconic(popup) &&
            (GetWindowLongW(popup, -20) & 0x08000000) == 0) // WS_EX_NOACTIVATE
        {
            // Only the selected window's own active dialog is an alternative.
            // Reject popups from another process, another owner or another desktop.
            nint ancestor = popup;
            for (int i = 0; i < 16 && ancestor != 0 && ancestor != owner; i++)
                ancestor = GetWindow(ancestor, 4); // GW_OWNER
            if (ancestor != owner || !Responsive(window, popup)) return 0;
            if (independent) return VisibleHere(popup, null) && GetLastActivePopup(owner) == popup ? popup : 0;
            var desktops = DesktopManager();
            if (desktops == null) return 0;
            try { return VisibleHere(popup, desktops) && GetLastActivePopup(owner) == popup ? popup : 0; }
            finally { Marshal.ReleaseComObject(desktops); }
        }
        return Responsive(window, owner) && !IsIconic(owner) ? owner : 0;
    }

    private static bool Responsive(LiveWindow window, nint hwnd) =>
        IsWindowVisible(hwnd) && IsWindowEnabled(hwnd) && !IsHungAppWindow(hwnd) &&
        GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid == window.ProcessId;

    // Re-read the same session, app and process on the current virtual desktop.
    // A disabled owner awaiting a modal dialog must be left alone.
    internal static bool CanArrange(LiveWindow row) => CanArrange(row, independent: false);

    private static bool CanArrange(LiveWindow row, bool independent)
    {
        try
        {
            using var pixels = new PixelScope();
            return row.Handle != 0 && row.ProcessId != 0 && row.ProcessId != Environment.ProcessId &&
                row.ProcessStarted > 0 && !string.IsNullOrEmpty(row.ImagePath) &&
                StillMatches(row, switching: true, independent: independent) && Responsive(row, row.Handle);
        }
        catch (Exception ex) when (Unavailable(ex)) { return false; }
    }

    private static bool Unavailable(Exception error) => error is COMException or InvalidComObjectException or
        InvalidCastException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or
        IOException or System.ComponentModel.Win32Exception or System.Security.SecurityException;

    internal static bool Place(LiveWindow window, WorkspaceBounds target, string state)
    {
        if (!target.Valid || state is not ("Normal" or "Maximized" or "Minimized")) return false;

        using var pixels = new PixelScope();
        var rect = new Rect(target.Left, target.Top, target.Right, target.Bottom);
        if (!Display(MonitorFromRect(in rect, 0), out var destination) || !StillMatches(window)) return false;

        const uint asyncPlacement = 4; // WPF_ASYNCWINDOWPLACEMENT
        var placement = new Placement
        {
            Size = (uint)Marshal.SizeOf<Placement>(),
            Flags = asyncPlacement,
            Show = state switch { "Maximized" => 3, "Minimized" => 7, _ => 4 }, // Avoid activation where possible.
            Min = new Point(-1, -1), Max = new Point(-1, -1),
            Normal = rect.Offset(-destination.InsetX, -destination.InsetY)
        };
        // Success means the request was accepted. The target application can
        // enforce its own sizing rules or process it later on its UI thread.
        return SetWindowPlacement(window.Handle, in placement);
    }

    internal static bool Raise(LiveWindow window, bool activate)
    {
        const int topmost = 0x8;
        const uint noSize = 1, noMove = 2, noActivate = 0x10, noOwnerZOrder = 0x200, asyncPosition = 0x4000;
        using var pixels = new PixelScope();
        nint hwnd = window.Handle;
        if (!StillMatches(window) || IsIconic(hwnd) || (GetWindowLongW(hwnd, -20) & topmost) != 0) return false;
        // HWND_TOP stays within the ordinary window band. Windows may decline
        // foreground activation even after an explicit user request.
        if (!SetWindowPos(hwnd, 0, 0, 0, 0, 0, noSize | noMove | noActivate | noOwnerZOrder | asyncPosition))
            return false;
        return !activate || (GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid == window.ProcessId &&
            SetForegroundWindow(hwnd));
    }

    private static bool StillMatches(LiveWindow window, bool switching = false, bool independent = false)
    {
        if (window.Handle == 0 || window.ProcessId == 0) return false;
        var desktops = independent ? null : DesktopManager();
        if (!independent && desktops == null) return false;
        try
        {
            // A recycled HWND or a change of virtual desktop invalidates a previously
            // selected window. Never use the title alone as authority to move it.
            var current = Inspect(window.Handle, desktops, false, new StringBuilder(512), switching);
            return current != null && current.ProcessId == window.ProcessId &&
                (!switching || string.Equals(current.ImagePath, window.ImagePath, StringComparison.OrdinalIgnoreCase)) &&
                current.Info.SessionKey == window.Info.SessionKey && current.Info.AppKey == window.Info.AppKey;
        }
        finally { if (desktops != null) Marshal.ReleaseComObject(desktops); }
    }

    // A null manager is explicitly requested only by the independent shell.
    // Explorer mode still fails closed if its virtual desktop query is unavailable.
    private static bool VisibleHere(nint hwnd, IVirtualDesktopManager? desktops) =>
        DwmGetWindowAttribute(hwnd, 14, out uint cloaked, sizeof(uint)) == 0 && cloaked == 0 &&
        (desktops == null ? OnShellDesktop(hwnd) :
            desktops.IsWindowOnCurrentVirtualDesktop(hwnd, out int here) == 0 && here != 0);

    private static LiveWindow? Inspect(nint hwnd, IVirtualDesktopManager? desktops, bool readTitle,
        StringBuilder buffer, bool switching)
    {
        if (!IsWindowVisible(hwnd) || hwnd == GetShellWindow()) return null;
        uint thread = GetWindowThreadProcessId(hwnd, out uint pid);
        if (thread == 0 || pid == 0 || pid == Environment.ProcessId) return null;
        const int tool = 0x80, appWindow = 0x40000, noActivate = 0x08000000;
        const int child = 0x40000000, caption = 0x00C00000, systemMenu = 0x80000;
        int style = GetWindowLongW(hwnd, -16), extra = GetWindowLongW(hwnd, -20);
        if ((style & child) != 0 || (extra & (tool | noActivate)) != 0 ||
            ((extra & appWindow) == 0 && (GetWindow(hwnd, 4) != 0 || (style & (caption | systemMenu)) == 0)))
            return null;
        if ((switching && IsHungAppWindow(hwnd)) || !VisibleHere(hwnd, desktops)) return null;

        if (GetClassNameW(hwnd, buffer.Clear(), 256) == 0) return null;
        string kind = buffer.ToString();
        if (kind is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
            "tooltips_class32" or "DV2ControlHost" or "XamlExplorerHostIslandWindow" or
            "CEF-OSC-WIDGET" or "#32768") return null;
        if (kind == "#32770" && (style & 0x20000) == 0 && (extra & appWindow) == 0 &&
            (desktops != null || GetWindow(hwnd, 4) != 0)) return null;

        using var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process.IsInvalid) return null;
        int length = buffer.Capacity;
        if (!QueryFullProcessImageNameW(process, 0, buffer.Clear(), ref length))
        {
            if (Marshal.GetLastPInvokeError() != 122) return null; // ERROR_INSUFFICIENT_BUFFER
            length = buffer.EnsureCapacity(32768);
            if (!QueryFullProcessImageNameW(process, 0, buffer.Clear(), ref length)) return null;
        }
        string path = buffer.ToString();
        string name = Path.GetFileNameWithoutExtension(path);
        string exe = name.ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(name) || exe is "HARTEN.DAYBREAK" or "DAYBREAK" or
            "STARTMENUEXPERIENCEHOST" or "SHELLEXPERIENCEHOST" or "SEARCHHOST" or "SEARCHAPP" or
            "TEXTINPUTHOST" or "WIDGETS" or "LOCKAPP" or "SYSTEMSETTINGSBROKER" ||
            (exe == "EXPLORER" && (desktops == null || kind is not ("CabinetWClass" or "ExploreWClass")))) return null;

        var placement = new Placement { Size = (uint)Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(hwnd, ref placement) || placement.Normal.Width <= 0 || placement.Normal.Height <= 0 ||
            !Display(MonitorFromWindow(hwnd, 2), out var display)) return null;
        // Non-tool top-level windows use workspace coordinates for rcNormalPosition.
        // Add only the selected display's left/top inset, never its screen origin.
        var bounds = placement.Normal.Offset(display.InsetX, display.InsetY).Bounds;
        string state = placement.Show switch { 2 => "Minimized", 3 => "Maximized", _ => "Normal" };

        // The per-window property store is separate from virtual desktops.
        // Keep app identities for packaged apps and browser profiles, while
        // allowing ordinary Win32 windows without a registered property store.
        string? model;
        try { model = WindowModel(hwnd); }
        catch (Exception ex) when (desktops == null && Unavailable(ex)) { model = null; }
        model ??= ProcessModel(process, buffer);
        if (exe == "APPLICATIONFRAMEHOST" && model == null) return null;
        string appKey = Digest(model == null ? "exe:" + path.ToUpperInvariant() : "id:" + model.ToUpperInvariant());
        if (!GetProcessTimes(process, out long created, out _, out _, out _) && switching) return null;
        string session = Digest(FormattableString.Invariant($"{hwnd:X}/{pid}/{created}/{thread}/{kind}"));
        string title = "";
        if (readTitle)
        {
            int copied = GetWindowTextW(hwnd, buffer.Clear(), buffer.Capacity);
            if (copied == buffer.Capacity - 1 && buffer.Capacity < 32768)
            {
                buffer.EnsureCapacity(32768);
                copied = GetWindowTextW(hwnd, buffer.Clear(), buffer.Capacity);
            }
            if (copied > 0) title = buffer.ToString();
        }
        if (GetWindowThreadProcessId(hwnd, out uint actual) != thread || actual != pid) return null;
        var info = new WorkspaceWindow(appKey, Friendly(name, model), session, title.Length == 0 ? "" : Digest(title),
            display.Device, display.Work.Bounds, bounds, state);
        return new LiveWindow(hwnd, pid, title, info, path, model) { ProcessStarted = created > 0 ? created : null };
    }

    private static string Friendly(string name, string? model) => name.ToUpperInvariant() switch
    {
        "EXPLORER" => "File Explorer", "CHROME" => "Google Chrome", "MSEDGE" => "Microsoft Edge",
        "FIREFOX" => "Firefox", "CODE" => "Visual Studio Code", "DEVENV" => "Visual Studio",
        "CHATGPT" => "ChatGPT", "CODEX" => "Codex", "NOTEPAD" => "Notepad",
        "WINDOWSTERMINAL" => "Windows Terminal", "TASKMGR" => "Task Manager",
        "CHARMAP" => "Character Map", "MSINFO32" => "System Information",
        "SYSTEMSETTINGS" => "Settings", "CALCULATORAPP" => "Calculator",
        "APPLICATIONFRAMEHOST" when model != null => model.Split('_', '!')[0].Split('.')[^1],
        _ => name
    };

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string? ProcessModel(SafeProcessHandle process, StringBuilder id)
    {
        int length = id.Capacity;
        return GetApplicationUserModelId(process, ref length, id.Clear()) == 0 && id.Length > 0 ? id.ToString() : null;
    }

    // Windows can assign a distinct taskbar identity to each window in a process.
    private static string? WindowModel(nint hwnd)
    {
        if (SHGetPropertyStoreForWindow(hwnd, typeof(IPropertyStore).GUID, out var store) != 0) return null;
        try
        {
            var key = new PropertyKey(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
            if (store.GetValue(in key, out var value) != 0) return null;
            try
            {
                string? text = value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : null; // VT_LPWSTR
                return string.IsNullOrWhiteSpace(text) ? null : text;
            }
            finally { PropVariantClear(ref value); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    private static IVirtualDesktopManager? DesktopManager()
    {
        try { return (IVirtualDesktopManager)new VirtualDesktopManager(); }
        catch (COMException) { return null; }
    }

    private static bool Display(nint monitor, out MonitorInfo info)
    {
        info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        return monitor != 0 && GetMonitorInfoW(monitor, ref info) && info.Work.Width > 0 && info.Work.Height > 0;
    }

    private readonly struct PixelScope : IDisposable
    {
        private readonly nint _previous;
        public PixelScope() => _previous = SetThreadDpiAwarenessContext(-4); // PER_MONITOR_AWARE_V2
        public void Dispose()
        {
            if (_previous != 0) SetThreadDpiAwarenessContext(_previous);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct Point(int X, int Y);
    [StructLayout(LayoutKind.Sequential)] private readonly record struct Rect(int Left, int Top, int Right, int Bottom)
    {
        internal int Width => Right - Left;
        internal int Height => Bottom - Top;
        internal WorkspaceBounds Bounds => new(Left, Top, Width, Height);
        internal Rect Offset(int x, int y) => new(Left + x, Top + y, Right + x, Bottom + y);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Placement
    {
        public uint Size, Flags, Show;
        public Point Min, Max;
        public Rect Normal;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public uint Size;
        public Rect Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        internal readonly int InsetX => Work.Left - Monitor.Left;
        internal readonly int InsetY => Work.Top - Monitor.Top;
        internal readonly WorkspaceScreen Screen => new(Device, Work.Bounds, (Flags & 1) != 0);
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct PropertyKey(Guid Format, uint Id);
    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type, Reserved1, Reserved2, Reserved3;
        public nint Pointer, Padding;
    }

    [ComImport, Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")]
    private class VirtualDesktopManager { }

    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(nint hwnd, out int current);
        [PreserveSig] int GetWindowDesktopId(nint hwnd, out Guid desktop);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey property);
        [PreserveSig] int GetValue(in PropertyKey key, out PropVariant value);
    }

    private delegate bool WindowCallback(nint hwnd, nint arg);
    private delegate bool MonitorCallback(nint monitor, nint dc, nint clip, nint arg);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint arg);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint arg);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(in Rect rect, uint flags);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetLastActivePopup(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(nint hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetWindowTextW(nint hwnd, StringBuilder text, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetClassNameW(nint hwnd, StringBuilder text, int size);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(nint hwnd, ref Placement placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(nint hwnd, in Placement placement);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, uint attribute, out uint value, int size);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder text, ref int size);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle process, out long created,
        out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetApplicationUserModelId(SafeProcessHandle process, ref int size, StringBuilder text);
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(nint hwnd, in Guid iid, out IPropertyStore store);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
}
