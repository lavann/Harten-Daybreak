using Microsoft.Win32.SafeHandles;
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace Daybreak;

internal readonly record struct ProcessActionResult(bool Success, string Message);

internal static class ProcessActions
{
    // Cheap selection filter only. Never treat the displayed name as authorization.
    internal static bool Candidate(ProcessLine? row) =>
        row is { Count: 1, Id: > 4, Started: > 0, Name.Length: > 4 } && row.Id != Environment.ProcessId &&
        row.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && row.Name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        Path.GetFileNameWithoutExtension(row.Name).ToUpperInvariant() is not
            ("HARTEN.DAYBREAK" or "DAYBREAK" or "EXPLORER" or "TASKMGR" or "SYSTEM" or "REGISTRY" or
             "DWM" or "SIHOST" or "SHELLEXPERIENCEHOST" or "STARTMENUEXPERIENCEHOST" or "SEARCHHOST" or
             "TEXTINPUTHOST" or "APPLICATIONFRAMEHOST" or "RUNTIMEBROKER" or "LOCKAPP" or "SVCHOST" or
             "CSRSS" or "WINLOGON" or "WININIT" or "SERVICES" or "LSASS" or "SMSS" or "SECURITYHEALTHUI");

    internal static ProcessActionResult Run(ProcessLine? row, bool endTask, Func<bool> confirm) =>
        RunCore(row, endTask, confirm, (pid, force) => new NativeTarget(pid, force));

    // The only native implementation is private. Tests inject inert snapshots
    // and record the order of requests without opening any real process.
    internal interface ITarget : IDisposable
    {
        Evidence? Inspect();
        bool Request(Evidence verified, bool endTask);
    }

    internal sealed record Evidence(int Pid, long Started, string Image, nint Window, uint Thread,
        bool SameUser, bool SameSession, bool Interactive, bool Elevated, bool Critical, bool Protected)
    {
        internal bool Eligible(ProcessLine row) =>
            Pid == row.Id && Started == row.Started && Window != 0 && Thread != 0 &&
            SameUser && SameSession && Interactive && !Elevated && !Critical && !Protected &&
            string.Equals(Path.GetFileName(Image), row.Name, StringComparison.OrdinalIgnoreCase);
    }

    internal static ProcessActionResult RunCore(ProcessLine? row, bool endTask, Func<bool> confirm,
        Func<int, bool, ITarget> open)
    {
        if (!Candidate(row) || row?.Id is not int pid)
            return new(false, "Select one ordinary app process. Expand a group to choose a single PID.");
        try
        {
            // Keep the original process object alive through confirmation. Never
            // request termination rights until the user has expressly agreed.
            using var original = open(pid, false);
            if (original.Inspect() is not { } first || !first.Eligible(row))
                return new(false, "Choose a non-elevated app with one visible window on this desktop.");
            if (!confirm()) return new(false, endTask ? "End task cancelled." : "Close window cancelled.");

            using var current = open(pid, endTask);
            if (current.Inspect() is not { } fresh || fresh != first || !fresh.Eligible(row))
                return new(false, "The app changed or became unavailable. Refresh and select it again.");
            if (!current.Request(fresh, endTask))
                return new(false, "Windows declined the request. Check the app in Windows Task Manager.");
            return new(true, endTask ? "End task requested for the selected process."
                : "Close requested. Check the app for a save prompt.");
        }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException or SecurityException or
            IOException or InvalidOperationException or ArgumentException or ExternalException or NotSupportedException)
        {
            return new(false, "Daybreak could not verify this app. Refresh or use Windows Task Manager.");
        }
    }

    private sealed class NativeTarget(int pid, bool force) : ITarget
    {
        private const uint QueryLimited = 0x1000, Synchronize = 0x100000, Terminate = 1, WaitTimeout = 258;
        private readonly SafeProcessHandle _process = OpenProcess(QueryLimited | Synchronize | (force ? Terminate : 0), false, pid);
        public void Dispose() => _process.Dispose();

        public Evidence? Inspect()
        {
            const int protectionLevelInfo = 7;
            const uint unprotected = 0xfffffffe;
            if (_process.IsInvalid || WaitForSingleObject(_process, 0) != WaitTimeout ||
                !GetProcessTimes(_process, out long started, out _, out _, out _) ||
                !IsProcessCritical(_process, out bool critical) || critical ||
                !GetProcessInformation(_process, protectionLevelInfo, out uint protection, sizeof(uint)) ||
                protection != unprotected) return null;

            var image = new StringBuilder(32768);
            int length = image.Capacity;
            if (!QueryFullProcessImageNameW(_process, 0, image, ref length)) return null;
            string path = image.ToString();
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
                string.IsNullOrWhiteSpace(windows) || path.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return null;

            const int tokenQuery = 8, tokenSessionId = 12, tokenElevation = 20, tokenUIAccess = 26;
            if (!OpenProcessToken(_process, tokenQuery, out var token)) return null;
            using (token)
            {
                if (!TokenValue(token, tokenSessionId, out uint session) || session == 0 ||
                    !ProcessIdToSessionId(Environment.ProcessId, out uint ownSession) || ownSession != session ||
                    !TokenValue(token, tokenElevation, out uint elevated) || elevated != 0 ||
                    !TokenValue(token, tokenUIAccess, out uint uiAccess) || uiAccess != 0 ||
                    !MediumIntegrity(token)) return null;

                using var own = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
                using var other = new WindowsIdentity(token.DangerousGetHandle());
                if (own.User == null || other.User is not { } user || !own.User.Equals(user) || other.IsSystem ||
                    other.Groups is not { } groups) return null;
                var sids = groups.OfType<SecurityIdentifier>();
                if (!sids.Any(s => s.IsWellKnown(WellKnownSidType.InteractiveSid)) ||
                    sids.Any(s => s.IsWellKnown(WellKnownSidType.ServiceSid))) return null;
            }

            nint hwnd = SingleWindow(pid);
            if (hwnd == 0 || !IsWindowEnabled(hwnd)) return null;
            uint thread = GetWindowThreadProcessId(hwnd, out int owner);
            if (thread == 0 || owner != pid) return null;
            return new Evidence(pid, started, path, hwnd, thread, SameUser: true, SameSession: true,
                Interactive: true, Elevated: false, Critical: critical, Protected: protection != unprotected);
        }

        public bool Request(Evidence verified, bool endTask)
        {
            if (endTask != force || WaitForSingleObject(_process, 0) != WaitTimeout ||
                !IsWindowVisible(verified.Window) || !IsWindowEnabled(verified.Window) ||
                GetWindowThreadProcessId(verified.Window, out int owner) != verified.Thread || owner != pid)
                return false;
            // No wait, retries, elevation, descendant traversal or automatic escalation.
            return endTask ? TerminateProcess(_process, 1) : PostMessageW(verified.Window, 0x0010, 0, 0); // WM_CLOSE
        }
    }

    private static bool TokenValue(SafeAccessTokenHandle token, int kind, out uint value) =>
        GetTokenInformation(token, kind, out value, sizeof(uint), out uint size) && size == sizeof(uint);

    private static bool MediumIntegrity(SafeAccessTokenHandle token)
    {
        // TOKEN_MANDATORY_LABEL starts with a SID pointer into the same buffer.
        const int integrity = 25, size = 128;
        nint data = Marshal.AllocHGlobal(size);
        try
        {
            return ReadTokenLabel(token, integrity, data, size, out _) &&
                new SecurityIdentifier(Marshal.ReadIntPtr(data)).Value == "S-1-16-8192";
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    private static nint SingleWindow(int pid)
    {
        nint candidate = 0;
        bool complete = EnumWindows((window, _) =>
        {
            if (GetWindowThreadProcessId(window, out int owner) == 0 || owner != pid || !IsWindowVisible(window))
                return true;
            const int tool = 0x80, noActivate = 0x08000000, child = 0x40000000, caption = 0x00c00000;
            int style = GetWindowLongW(window, -16), extra = GetWindowLongW(window, -20);
            if ((extra & (tool | noActivate)) != 0 || (style & child) != 0) return true;
            if (candidate != 0 || GetWindow(window, 4) != 0 || (style & caption) != caption) return false;
            candidate = window;
            return true;
        }, 0);
        if (!complete || candidate == 0 ||
            DwmGetWindowAttribute(candidate, 14, out uint cloaked, sizeof(uint)) != 0 || cloaked != 0) return 0;
        var desktops = (IVirtualDesktopManager)new VirtualDesktopManager();
        try { return desktops.IsWindowOnCurrentVirtualDesktop(candidate, out int here) == 0 && here != 0 ? candidate : 0; }
        finally { Marshal.ReleaseComObject(desktops); }
    }

    [ComImport, Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")]
    private class VirtualDesktopManager { }
    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(nint window, out int current);
    }

    private delegate bool WindowCallback(nint hwnd, nint arg);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint arg);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint key, out uint value, int size);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle process,
        out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool GetProcessInformation(SafeProcessHandle process, int kind, out uint value, uint size);
    [DllImport("kernel32.dll")] private static extern bool IsProcessCritical(SafeProcessHandle process, out bool critical);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle process, uint timeout);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(int pid, out uint session);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder image, ref int length);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(SafeProcessHandle process, int flags, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind,
        out uint value, uint size, out uint returned);
    [DllImport("advapi32.dll", EntryPoint = "GetTokenInformation")] private static extern bool ReadTokenLabel(
        SafeAccessTokenHandle token, int kind, nint data, uint size, out uint returned);
}
