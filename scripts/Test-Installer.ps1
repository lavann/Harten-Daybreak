#requires -Version 7.3
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Assets,[Parameter(Mandatory)][string]$Version)
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows'){
    throw 'Installer lifecycle checks require a disposable GitHub-hosted Windows runner.'
}
$stage=[IO.Directory]::CreateTempSubdirectory('DaybreakSetup-').FullName
$exe=Join-Path $Assets "Harten.Daybreak-v$Version-win-x64.exe"
$msi=Join-Path $Assets "Harten.Daybreak-v$Version-win-x64.msi"
$installed=Join-Path $env:LOCALAPPDATA 'Programs/Harten Daybreak/Harten.Daybreak.exe'
$key='HKCU:\Software\Harten\Daybreak\Installer'
$shortcut=Join-Path ([Environment]::GetFolderPath('Programs')) 'Harten Daybreak.lnk'
if((Test-Path $installed) -or (Test-Path $key) -or (Test-Path $shortcut)){throw 'Expected an unused runner account.'}
$previous=Join-Path $stage 'baseline.msi'
& "$PSScriptRoot/Build-Installer.ps1" -Executable $exe -Version '3.35.0' -OutputPath $previous
function Invoke-SetupCheck([string]$Name,[string]$Verb,[string]$Package,[int]$Code=0) {
    $log=Join-Path $stage "$Name.log"
    $p=Start-Process -FilePath "$env:WINDIR/System32/msiexec.exe" -ArgumentList "$Verb `"$Package`" /qn /norestart /l*v `"$log`"" -WindowStyle Hidden -PassThru -Wait
    if($p.ExitCode -ne $Code){
        Get-Content $log | Select-String 'Return value 3|Error [0-9]+' -Context 2,0 | Select-Object -Last 12
        throw "$Name exited with $($p.ExitCode) instead of $Code."
    }
}
function Confirm-SetupVersion([string]$Expected) {
    if((Get-ItemPropertyValue -LiteralPath $key -Name Version) -ne $Expected -or !(Test-Path $shortcut) -or
        (Get-FileHash $installed).Hash -ne (Get-FileHash $exe).Hash){throw "Unexpected installation for $Expected."}
}
Invoke-SetupCheck baseline /i $previous
Confirm-SetupVersion '3.35.0'
Invoke-SetupCheck upgrade /i $msi
Confirm-SetupVersion $Version
Invoke-SetupCheck downgrade /i $previous 1603
Confirm-SetupVersion $Version
Invoke-SetupCheck uninstall /x $msi
if((Test-Path $installed) -or (Test-Path $shortcut)){throw 'Incomplete removal.'}
Invoke-SetupCheck rollback /i $previous
Confirm-SetupVersion '3.35.0'
Invoke-SetupCheck cleanup /x $previous
Write-Output 'PASS per-user MSI install, upgrade, downgrade protection, removal and rollback using an older package version fixture.'
