using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;

namespace Daybreak;

// A read-only classification for one sample. An action must verify its own fresh evidence.
internal sealed class BackgroundApps
{
    private static readonly char[] InvalidName = Path.GetInvalidFileNameChars();
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "Harten.Daybreak.exe", "Daybreak.exe", "Explorer.exe", "Taskmgr.exe", "System.exe", "Registry.exe",
        "dwm.exe", "sihost.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe", "SearchHost.exe",
        "SearchApp.exe", "SearchIndexer.exe", "TextInputHost.exe", "ApplicationFrameHost.exe", "RuntimeBroker.exe",
        "LockApp.exe", "svchost.exe", "csrss.exe", "winlogon.exe", "wininit.exe", "services.exe", "lsass.exe",
        "smss.exe", "SecurityHealthUI.exe", "SecurityHealthSystray.exe", "MsMpEng.exe", "ctfmon.exe",
        "dllhost.exe", "conhost.exe", "taskhostw.exe", "ShellHost.exe", "fontdrvhost.exe"
    };

    private readonly HashSet<int> _windowOwners;
    private readonly SecurityIdentifier _user;
    private readonly uint _session;
    private readonly char[] _image = new char[1024];

    private BackgroundApps(HashSet<int> windowOwners, SecurityIdentifier user, uint session)
    {
        _windowOwners = windowOwners;
        _user = user;
        _session = session;
    }

    internal static IReadOnlyList<ProcessRow> Select(IReadOnlyList<ProcessRow> processes) =>
        processes.Where(p => p.IsBackground && Candidate(p.Id, p.Name, p.Started)).ToArray();

    internal static bool Candidate(int id, string name, long? started) =>
        id > 4 && id != Environment.ProcessId && started > 0 && name is { Length: > 4 } &&
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && name.IndexOfAny(InvalidName) < 0 &&
        !name.StartsWith("Harten.Daybreak-", StringComparison.OrdinalIgnoreCase) && !Excluded.Contains(name);

    internal static bool SupportedImage(string image, string name) => SupportedImage(image.AsSpan(), name,
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.ProcessPath);

    internal static bool SupportedImage(ReadOnlySpan<char> image, string name, string windows, string? ownImage)
    {
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        return !string.IsNullOrWhiteSpace(windows) && !string.IsNullOrWhiteSpace(ownImage) &&
            image.Length >= 4 && char.IsAsciiLetter(image[0]) && image[1] == ':' && image[2] == '\\' &&
            !image.Contains('/') && !image[2..].Contains(':') && !image.Contains(@"\..\", comparison) &&
            !image.Contains(@"\.\", comparison) && !image.Equals(ownImage, comparison) &&
            !(image.StartsWith(windows, comparison) && image.Length > windows.Length && image[windows.Length] == '\\') &&
            Path.GetFileName(image).Equals(name, comparison);
    }

    // Do not filter by desktop, caption, ownership, window style or DWM cloaking.
    // An owned popup or a window on another virtual desktop still counts.
    internal static bool HasWindow(bool visible, bool iconic) => visible || iconic;

    internal static BackgroundApps? Capture()
    {
        try
        {
            if (!OperatingSystem.IsWindows() || !ProcessIdToSessionId(Environment.ProcessId, out uint session) ||
                session == 0) return null;
            using var own = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
            if (own.User is not { } user || own.IsSystem) return null;
            var owners = new HashSet<int>();
            bool complete = EnumWindows((hwnd, _) =>
            {
                if (!HasWindow(IsWindowVisible(hwnd), IsIconic(hwnd))) return true;
                if (GetWindowThreadProcessId(hwnd, out int pid) == 0 || pid <= 0) return false;
                owners.Add(pid);
                return true;
            }, 0);
            return complete && owners.Count > 0 ? new BackgroundApps(owners, user, session) : null;
        }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }

    internal readonly record struct Access(uint Session, bool SameUser, bool Interactive, bool Service,
        bool Elevated, bool UiAccess, bool Medium, bool Critical, bool Protected)
    {
        internal bool Allowed(uint ownSession) => Session != 0 && Session == ownSession && SameUser &&
            Interactive && !Service && !Elevated && !UiAccess && Medium && !Critical && !Protected;
    }

    // Use the same query-only handle that provided the creation time and counters.
    // Unknown or inaccessible evidence always leaves the process out of this view.
    internal uint? Inspect(SafeProcessHandle process, int id, string name, long? started)
    {
        const int tokenQuery = 8, tokenSession = 12, tokenElevation = 20, tokenUiAccess = 26;
        const int protectionInfo = 7;
        const uint unprotected = 0xfffffffe;
        if (process.IsInvalid || _windowOwners.Contains(id) || !Candidate(id, name, started)) return null;
        try
        {
            if (!ProcessIdToSessionId(id, out uint session) || session != _session) return null;
            int length = _image.Length;
            if (!QueryFullProcessImageNameW(process, 0, _image, ref length) ||
                !SupportedImage(_image.AsSpan(0, length), name,
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.ProcessPath)) return null;
            if (!IsProcessCritical(process, out bool critical) ||
                !GetProcessInformation(process, protectionInfo, out uint protection, sizeof(uint)) ||
                !OpenProcessToken(process, tokenQuery, out var token)) return null;
            using (token)
            {
                if (!TokenValue(token, tokenSession, out uint login) ||
                    !TokenValue(token, tokenElevation, out uint elevated) ||
                    !TokenValue(token, tokenUiAccess, out uint uiAccess)) return null;
                using var other = new WindowsIdentity(token.DangerousGetHandle());
                if (other.User == null || other.IsSystem || other.Groups == null) return null;
                bool interactive = false, service = false;
                foreach (SecurityIdentifier sid in other.Groups)
                {
                    interactive |= sid.IsWellKnown(WellKnownSidType.InteractiveSid);
                    service |= sid.IsWellKnown(WellKnownSidType.ServiceSid);
                }
                var access = new Access(login, _user.Equals(other.User), interactive, service,
                    elevated != 0, uiAccess != 0, MediumIntegrity(token), critical, protection != unprotected);
                if (!access.Allowed(_session)) return null;
            }
            uint priority = GetPriorityClass(process);
            return priority == 0 ? null : priority;
        }
        catch (Exception e) when (Unavailable(e)) { return null; }
        finally { Array.Clear(_image); }
    }

    private static bool Unavailable(Exception e) => e is SecurityException or UnauthorizedAccessException or
        InvalidOperationException or ArgumentException or ExternalException or NotSupportedException or
        EntryPointNotFoundException or DllNotFoundException or IOException;

    private static bool TokenValue(SafeAccessTokenHandle token, int kind, out uint value) =>
        GetTokenInformation(token, kind, out value, sizeof(uint), out uint size) && size == sizeof(uint);

    private static bool MediumIntegrity(SafeAccessTokenHandle token)
    {
        const int integrity = 25, capacity = 128;
        nint buffer = Marshal.AllocHGlobal(capacity);
        try
        {
            return ReadLabel(token, integrity, buffer, capacity, out _) &&
                new SecurityIdentifier(Marshal.ReadIntPtr(buffer)).Value == "S-1-16-8192";
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private delegate bool WindowCallback(nint hwnd, nint arg);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint arg);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(int pid, out uint session);
    [DllImport("kernel32.dll")] private static extern uint GetPriorityClass(SafeProcessHandle process);
    [DllImport("kernel32.dll")] private static extern bool IsProcessCritical(SafeProcessHandle process, out bool critical);
    [DllImport("kernel32.dll")] private static extern bool GetProcessInformation(SafeProcessHandle process, int kind, out uint value, uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, [Out] char[] image, ref int size);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(SafeProcessHandle process, int access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind,
        out uint value, uint size, out uint returned);
    [DllImport("advapi32.dll", EntryPoint = "GetTokenInformation")] private static extern bool ReadLabel(
        SafeAccessTokenHandle token, int kind, nint data, uint size, out uint returned);
}
