# Disposable GitHub-hosted VMs only. This test temporarily releases the
# guest's Explorer desktop and restores it before the runner is discarded.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Package,[string]$Reference)
$ErrorActionPreference='Stop'
$os = Get-CimInstance Win32_OperatingSystem
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:RUNNER_OS -ne 'Windows' -or $os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000 -or
    !$env:RUNNER_TEMP -or ![Environment]::UserInteractive) { throw 'Only for a disposable, interactive GitHub Windows 11 guest.' }
Write-Output "$($os.Caption) $($os.Version) $($os.OSArchitecture)"
Add-Type -Path "$PSScriptRoot/GuestExplorer.cs"
$explorer = Join-Path $env:SystemRoot explorer.exe
function Test-ExplorerDesktop {
    $id = [GuestExplorer]::Owner()
    return $id -gt 0 -and (Get-Process -Id $id -ErrorAction SilentlyContinue).Path -eq $explorer
}
function Exit-GuestDesktop {
    if (!(Test-ExplorerDesktop)) { throw 'Expected Explorer on the initial guest desktop.' }
    $shell = Get-Process -Id ([GuestExplorer]::Owner())
    [GuestExplorer]::Exit($shell,$explorer)
    if (!$shell.WaitForExit(15000) -or [GuestExplorer]::Owner() -ne 0) { throw 'Guest desktop did not stop.' }
    Write-Output 'Explorer released the guest desktop.'
}
function Wait-GuestDesktop {
    for ($i=0; $i -lt 100; $i++) {
        if ((Test-ExplorerDesktop) -and [GuestExplorer]::Tray()) { return }
        Start-Sleep -Milliseconds 200
    }
    throw 'No Explorer desktop and tray after recovery.'
}

$dir=(Resolve-Path -LiteralPath $Package).Path
if (!$dir.StartsWith([IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Expected a temporary copy of the portable package.'
}
$launcher=Join-Path $dir 'Daybreak.Shell.exe'
$app=Join-Path $dir 'Harten.Daybreak.exe'
$setup=Join-Path $dir 'Set-DaybreakShell.ps1'
$flag=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Harten\Daybreak\explorer-only.flag'
$policy='HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\System'
$trace=Join-Path ([IO.Path]::GetTempPath()) 'daybreak-guest.log'
function Get-GuestPolicy { (Get-ItemProperty -LiteralPath $policy -Name Shell -ErrorAction SilentlyContinue).Shell }
if ($null -ne (Get-GuestPolicy) -or (Test-Path -LiteralPath $flag) -or !(Test-ExplorerDesktop)) {
    throw 'Expected a clean VM account and Explorer desktop.'
}
"Windows 11 desktop SHA256 $((Get-FileHash -LiteralPath $app).Hash)"
"Independent launcher SHA256 $((Get-FileHash -LiteralPath $launcher).Hash)"
function Invoke-GuestShell([string]$Mode,[int]$Expected) {
    if ($Mode -notin 'latched','missing') { & $setup -Action Enable -Confirm:$false | Out-Null }
    $command=Get-GuestPolicy
    if ($command -cne ('"'+$launcher+'"')) { throw 'Unexpected registered shell path.' }
    if ((Test-Path -LiteralPath $flag) -ne ($Mode -eq 'latched')) { throw 'Unexpected recovery state.' }
    [IO.File]::WriteAllText($trace,'')
    $env:DAYBREAK_GUEST_TEST=$Mode
    Exit-GuestDesktop
    $watch=[Diagnostics.Stopwatch]::StartNew()
    # Start the exact policy target on the existing default desktop. This
    # exercises the handoff and recovery, not a logoff or simulated logon.
    $p=Start-Process -FilePath $command.Trim('"') -WorkingDirectory $dir -WindowStyle Hidden -PassThru
    if ($Mode -eq 'supervisor') {
        # Simulate losing just the launched guard. The live desktop must
        # independently release its tray and start Explorer in this VM.
        while (!$p.HasExited -and $watch.Elapsed.TotalSeconds -lt 55 -and
               (Get-Content -LiteralPath $trace) -notcontains 'ready') { Start-Sleep -Milliseconds 250 }
        if ($p.HasExited -or $p.Path -ne $launcher -or (Get-Content -LiteralPath $trace) -notcontains 'ready') {
            throw 'No supervised test desktop.'
        }
        $p.Kill()
        Wait-GuestDesktop
    }
    if (!$p.WaitForExit(90000)) { throw "Launcher timeout during $Mode." }
    $logs=Get-Content -LiteralPath $trace
    $logs | ForEach-Object { "Guest $Mode | $_" }
    if ($Mode -eq 'supervisor') {
        if ($logs -notcontains 'supervisor-lost') { throw 'The worker did not observe supervisor loss.' }
    } elseif ($p.ExitCode -ne $Expected) { throw "$Mode exited with $($p.ExitCode), expected $Expected." }
    if ($Mode -eq 'apps' -and $logs -notcontains 'success') { throw 'Replacement UI checks did not finish.' }
    if ($Mode -eq 'apps' -and !($logs -like 'MEMORY Rust shell supervisor *')) {throw 'Shell supervisor memory unavailable.'}
    if ($Mode -eq 'baseline' -and !($logs -like 'MEMORY Managed shell supervisor *')) {throw 'Reference measurement unavailable.'}
    if ($Mode -eq 'apps' -and $logs -notcontains 'resources-ready') { throw 'Independent resource checks did not finish.' }
    if ($Mode -eq 'apps' -and $logs -notcontains 'direct2d-ready') { throw 'Independent native taskbar checks did not finish.' }
    if ($Mode -eq 'apps' -and $logs -notcontains 'decisions-ready') { throw 'Independent permission checks did not finish.' }
    if ($Mode -eq 'apps' -and $env:DAYBREAK_REQUIRE_NATIVE -eq '1' -and $logs -notcontains 'search-ready Rust') {
        throw 'The independent shell did not exercise native filename search.'
    }
    if ($Mode -in 'exit','stall' -and $logs -notcontains "worker-$Mode") { throw 'Failure exercise did not run.' }
    if ($Mode -in 'latched','missing' -and $logs) { throw 'A worker started during recovery.' }
    Wait-GuestDesktop
    if (!(Test-Path -LiteralPath $flag -PathType Leaf)) { throw 'Explorer recovery not retained.' }
    "PASS Windows 11 $Mode | Explorer desktop and tray restored | $($watch.Elapsed.TotalSeconds.ToString('0.0'))s"
}
try {
    & $setup -Action Enable -WhatIf
    if ($null -ne (Get-GuestPolicy)) { throw 'Dry run changed shell policy.' }
    if ($Reference) {
        $ref=(Resolve-Path -LiteralPath $Reference).Path
        if (!$ref.StartsWith([IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)) {
            throw 'Expected the reference in the disposable runner folder.'
        }
        $rust=[IO.File]::ReadAllBytes($launcher)
        try {
            [IO.File]::Copy($ref,$launcher,$true)
            Invoke-GuestShell baseline 0
        } finally { [IO.File]::WriteAllBytes($launcher,$rust) }
    }
    Invoke-GuestShell apps 0
    Invoke-GuestShell latched 0
    Invoke-GuestShell exit 15
    Invoke-GuestShell supervisor 0
    Invoke-GuestShell stall 16
    & $setup -Action Enable -Confirm:$false | Out-Null
    $parked=Join-Path $dir 'worker-away.exe'
    Rename-Item -LiteralPath $app -NewName 'worker-away.exe'
    try { Invoke-GuestShell missing 10 }
    finally { Rename-Item -LiteralPath $parked -NewName 'Harten.Daybreak.exe' }
} finally {
    if ((Get-GuestPolicy) -ceq ('"'+$launcher+'"')) { & $setup -Action Disable -Confirm:$false | Out-Null }
    if (!(Test-ExplorerDesktop)) { Start-Process -FilePath $explorer -WindowStyle Hidden }
    Wait-GuestDesktop
    if ($null -ne (Get-GuestPolicy)) { throw 'Guest policy cleanup failed.' }
    'PASS Windows 11 | Per-user policy removed'
}
