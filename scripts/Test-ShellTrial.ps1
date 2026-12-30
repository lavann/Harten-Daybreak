#requires -Version 7.3
# CI gate. Do not run an automated desktop switch on a developer's machine or self-hosted runner.
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $Executable, [switch] $Endurance)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:RUNNER_OS -cne 'Windows') { throw 'A disposable GitHub-hosted Windows VM is required.' }
$file = Get-Item -LiteralPath $Executable
if ($file.Name -cnotmatch '^Harten\.Daybreak-v\d+\.\d+\.\d+-win-x64\.exe$' -or
    $file.VersionInfo.ProductVersion -cne ($file.Name.Split('-')[1].Substring(1) + '+' + $env:GITHUB_SHA)) {
    throw 'Unexpected package identity.'
}
$work = [IO.Directory]::CreateTempSubdirectory('daybreak-vm-check-').FullName
$report = Join-Path $work 'shell-vm-check.txt'
$before = (Get-FileHash -LiteralPath $file.FullName).Hash
$scenario = if ($Endurance) { '--shell-vm-endurance' } else { '--shell-vm-check' }
$worker = Start-Process -FilePath $file.FullName -ArgumentList $scenario -WorkingDirectory $work -WindowStyle Hidden -PassThru
if (!$worker.WaitForExit(250000)) { throw 'VM trial timed out. Discard this runner.' }
if (!(Test-Path -LiteralPath $report)) { throw "No VM evidence was produced. Exit $($worker.ExitCode)." }
$lines = Get-Content -LiteralPath $report
$lines | ForEach-Object { Write-Output $_ }
if ($worker.ExitCode -ne 0) { throw "VM recovery did not pass. Exit $($worker.ExitCode)." }
if ($Endurance) {
    foreach ($entry in 'ENTER timed', 'APPS timed', 'ENDURANCE verified', 'PASS timed') {
        if (@($lines | Where-Object { $_ -clike "$entry *" }).Count -ne 1) { throw "Missing evidence for $entry." }
    }
    if (@($lines | Where-Object { $_ -cmatch '^CLEAN timed · launched [1-9][0-9]*, stopped [1-9][0-9]*, remaining 0$' }).Count -ne 1) {
        throw "Endurance cleanup failed."
    }
    if ((Get-FileHash -LiteralPath $file.FullName).Hash -cne $before) { throw 'Package changed during endurance test.' }
    Write-Output "PASS endurance VM gate · SHA256 $before"
    return
}
foreach ($entry in 'TASKBAR Command Centre', 'TRAY return', 'ARRANGE Command Centre', 'ARRANGE shell', 'CODEX sidebar', 'ONLY taskbar', 'GUARD crash', 'DESKTOP controls', 'RECYCLE verified', 'SHARE loopback', 'PERSONALISE shell', 'PERFORMANCE shell', 'ACTIVITY shell', 'SESSIONS Command Centre', 'SESSIONS shell', 'PARITY shell', 'AGENTS shell', 'SWITCH shell', 'ACCESS shell') {
    if (@($lines | Where-Object { $_ -clike "$entry *" }).Count -ne 1) {
        throw "Missing or duplicate evidence for $entry."
    }
}
if (!($lines -like 'DIRECT2D Command Centre *')) { throw 'Missing native taskbar checks.' }
if ($env:DAYBREAK_REQUIRE_NATIVE -eq '1' -and !($lines -like 'SEARCH Command Centre · Rust *')) {
    throw 'The packaged Command Centre did not report native search.'
}
if (!($lines -like 'DECISIONS Command Centre *')) { throw 'Missing permission review evidence.' }
foreach ($test in 'return', 'exit', 'stall', 'disconnect') {
    if (@($lines | Where-Object { $_ -clike "ENTER $test *" }).Count -ne 1 -or
        @($lines | Where-Object { $_ -clike "APPS $test *" }).Count -ne 1 -or
        @($lines | Where-Object { $_ -cmatch "^CLEAN $test · launched [1-9][0-9]*, stopped [1-9][0-9]*, remaining 0$" }).Count -ne 1 -or
        @($lines | Where-Object { $_ -clike "PASS $test *" }).Count -ne 1) {
        throw "Missing or duplicate evidence for $test."
    }
}
if (@($lines | Where-Object { $_ -clike 'APP winver.exe *' }).Count -ne 1) {
    throw 'About Windows was not verified.'
}
if (@($lines | Where-Object { $_ -clike 'FILES return *' }).Count -ne 1 -or
    @($lines | Where-Object { $_ -clike 'FILES *' }).Count -ne 1) {
    throw 'Missing or duplicate Daybreak Files exercise evidence.'
}
if (@($lines | Where-Object { $_ -clike 'PASS not-ready *' }).Count -ne 1 -or
    @($lines | Where-Object { $_ -ceq 'CLEAN not-ready · launched 0, stopped 0, remaining 0' }).Count -ne 1 -or
    @($lines | Where-Object { $_ -clike 'ENTER not-ready *' }).Count -ne 0) {
    throw 'The startup timeout did not keep Explorer active.'
}
if ((Get-FileHash -LiteralPath $file.FullName).Hash -cne $before) { throw 'The package changed during testing.' }
Write-Output "PASS shell VM recovery gate · SHA256 $before"
