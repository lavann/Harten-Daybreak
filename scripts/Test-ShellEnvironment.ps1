#requires -Version 7.3
# Read-only. Never starts Explorer, changes a shell setting or switches a desktop.
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'This check requires Windows.' }
if (!('DaybreakShellEnvironment' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;

public static class DaybreakShellEnvironment {
    [DllImport("user32.dll")] static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint tid);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformationW(
        IntPtr obj, int key, StringBuilder data, int bytes, out int needed);
    [DllImport("user32.dll")] static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    static bool Named(IntPtr obj, string expected) {
        var name = new StringBuilder(256);
        return obj != IntPtr.Zero && GetUserObjectInformationW(obj, 2, name, name.Capacity*2, out _) &&
            string.Equals(name.ToString(), expected, StringComparison.OrdinalIgnoreCase);
    }
    public static bool Interactive() => Named(GetProcessWindowStation(), "WinSta0");
    public static bool DefaultDesktop() => Named(GetThreadDesktop(GetCurrentThreadId()), "Default");
    public static bool CanReturn() {
        // Check access to the current input desktop without switching it.
        IntPtr input = OpenInputDesktop(0, false, 0x101);
        try { return Named(input,"Default"); }
        finally { if(input != IntPtr.Zero) CloseDesktop(input); }
    }
    public static uint ShellOwner() {
        uint pid;
        return GetWindowThreadProcessId(GetShellWindow(), out pid) == 0 ? 0 : pid;
    }
}
'@
}
$owner = [DaybreakShellEnvironment]::ShellOwner()
$explorer = $false
if ($owner) {
    $shell = Get-Process -Id $owner -ErrorAction SilentlyContinue
    $explorer = $null -ne $shell -and $shell.Path -eq (Join-Path $env:SystemRoot 'explorer.exe')
}
$station = [DaybreakShellEnvironment]::Interactive()
$desktop = [DaybreakShellEnvironment]::DefaultDesktop()
$input = [DaybreakShellEnvironment]::CanReturn()
Write-Output "Shell environment · interactive=$station default=$desktop input=$input explorer=$explorer"
