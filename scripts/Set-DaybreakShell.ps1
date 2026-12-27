#requires -Version 5.1
<#
.SYNOPSIS
Inspect or change the Windows Custom User Interface policy for this account.
.DESCRIPTION
Use a disposable Windows 11 test account. Extract the portable ZIP to a
permanent local folder first. Changes take effect at the next sign-in.
Keep both executables and this script together until you disable the policy.
To recover, open Task Manager with Ctrl+Alt+Delete and run PowerShell.
Run this script from the original folder with -Action Disable.
https://learn.microsoft.com/windows/client-management/mdm/policy-csp-admx-winlogon#customshell
.EXAMPLE
.\Set-DaybreakShell.ps1
.EXAMPLE
.\Set-DaybreakShell.ps1 -Action Enable -WhatIf
.EXAMPLE
.\Set-DaybreakShell.ps1 -Action Disable
#>
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [ValidateSet('Status', 'Enable', 'Disable')]
    [string] $Action = 'Status'
)

$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
    throw 'Daybreak shell setup requires Windows 11 Pro, Education, Enterprise or IoT Enterprise.'
}

$os = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -Name CurrentBuildNumber, EditionID, InstallationType
if ($os.InstallationType -ne 'Client' -or [int]$os.CurrentBuildNumber -lt 22000 -or
    $os.EditionID -notmatch '^(Professional(Education|Workstation)?N?|EducationN?|EnterpriseS?N?(Eval)?|IoTEnterpriseS?(Eval)?)$') {
    throw 'Use a Windows 11 Pro, Education, Enterprise or IoT Enterprise test account.'
}

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (!$identity.IsAuthenticated -or $identity.IsSystem -or ![Environment]::UserInteractive -or
    [Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0) {
    throw 'Run setup directly from the signed-in Windows test account.'
}

$launcher = Join-Path $PSScriptRoot 'Daybreak.Shell.exe'
$app = Join-Path $PSScriptRoot 'Harten.Daybreak.exe'
$command = '"' + $launcher + '"'
$profileRoot = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
if (!$profileRoot) { throw 'The local application data folder is unavailable for this account.' }
$flag = Join-Path $profileRoot 'Harten\Daybreak\explorer-only.flag'
$subkey = 'Software\Microsoft\Windows\CurrentVersion\Policies\System'
$target = "$($identity.Name) at next sign-in"

function Get-DaybreakShellState {
    param($Key)
    # A blank, malformed or expandable value can belong to another policy.
    if ($null -eq $Key -or $Key.GetValueNames() -notcontains 'Shell') { return 'Disabled' }
    if ($Key.GetValueKind('Shell') -eq [Microsoft.Win32.RegistryValueKind]::String -and
        [string]::Equals($Key.GetValue('Shell', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames),
            $command, [StringComparison]::Ordinal)) { return 'Enabled' }
    return 'Other'
}

function Read-DaybreakShellState {
    $readKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($subkey, $false)
    try { Get-DaybreakShellState $readKey }
    finally { if ($null -ne $readKey) { $readKey.Dispose() } }
}

$state = Read-DaybreakShellState
Write-Output "Account $($identity.Name) | Daybreak shell policy $state | Launcher $launcher"
if (Test-Path -LiteralPath $flag) {
    Write-Output 'Explorer recovery is active. Enable clears this override after confirmation.'
}
if ($state -eq 'Other') {
    $conflict = 'A different Custom User Interface value exists. Daybreak leaves it unchanged, even if blank.'
    if ($Action -eq 'Status') { Write-Warning $conflict; return }
    throw $conflict
}
if ($Action -eq 'Status') { return }

if ($Action -eq 'Enable') {
    if ($PSScriptRoot -notmatch '^[a-z]:\\' -or [IO.DriveInfo]::new([IO.Path]::GetPathRoot($PSScriptRoot)).DriveType -ne 'Fixed') {
        throw 'Extract the portable ZIP to a permanent folder on a local fixed drive.'
    }
    foreach ($file in $launcher, $app) {
        if (!(Test-Path -LiteralPath $file -PathType Leaf) -or
            ((Get-Item -LiteralPath $file -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Missing or linked executable $file. Extract the complete portable ZIP first."
        }
    }
    $operation = "Use $command instead of Explorer and clear the Explorer recovery override. Use a disposable test account. Keep the files here until you run -Action Disable"
}
else {
    if ($state -eq 'Disabled') { Write-Output 'No shell policy to remove.'; return }
    $operation = "Remove only this folder's Daybreak policy and return to the default Windows shell"
}
if (!$PSCmdlet.ShouldProcess($target, $operation)) { return }

# Recheck after confirmation and use the same key handle for the change.
# Never remove the shared System key or modify any other setting.
$key = $null
try {
    if ($Action -eq 'Enable') { $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($subkey) }
    else { $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($subkey, $true) }
    if ($null -eq $key -or (Get-DaybreakShellState $key) -ne $state) {
        throw 'The shell policy changed during confirmation. Run Status again.'
    }
    if ($Action -eq 'Enable') {
        if ($state -eq 'Disabled') {
            $key.SetValue('Shell', $command, [Microsoft.Win32.RegistryValueKind]::String)
        }
        if ((Read-DaybreakShellState) -ne 'Enabled') { throw 'Could not verify the Daybreak policy. Check Status before signing out.' }
        try {
            # A fresh account may not even have a Daybreak data directory.
            if (Test-Path -LiteralPath $flag -PathType Leaf) { [IO.File]::Delete($flag) }
            if (Test-Path -LiteralPath $flag) { throw 'The recovery override is still present.' }
        }
        catch {
            if ($state -eq 'Disabled' -and (Get-DaybreakShellState $key) -eq 'Enabled') {
                $key.DeleteValue('Shell', $true)
            }
            throw "Could not clear the Explorer recovery override. Check Status before signing out. $($_.Exception.Message)"
        }
        Write-Output 'Enabled for the next sign-in. Run -Action Disable before moving or deleting the package.'
    }
    else {
        $key.DeleteValue('Shell', $true)
        if ((Read-DaybreakShellState) -ne 'Disabled') { throw 'Could not verify removal. Check Status before signing out.' }
        Write-Output 'Disabled for the next sign-in. Running applications are unchanged.'
    }
}
catch [UnauthorizedAccessException], [System.Security.SecurityException] {
    throw 'Windows denied access to this account policy. Check Status before signing out. Managed accounts may restrict this setting.'
}
finally { if ($null -ne $key) { $key.Dispose() } }
