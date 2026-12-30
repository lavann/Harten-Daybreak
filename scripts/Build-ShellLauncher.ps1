# Managed reference for the disposable Windows 11 memory comparison only.
# Build-Recovery.ps1 produces the Rust supervisor shipped with the application.
param([Parameter(Mandatory)][string]$OutputPath)
$ErrorActionPreference='Stop'
$sdk = (dotnet --version).Trim()
$compiler = Join-Path (Split-Path (Get-Command dotnet.exe).Source) "sdk\$sdk\Roslyn\bincore\csc.dll"
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$refs = 'mscorlib','System','System.Core','System.Drawing','System.Windows.Forms' | ForEach-Object { "-r:$fx\$_.dll" }
dotnet exec $compiler -nologo -noconfig -nostdlib -deterministic+ -optimize+ -nullable:enable -warnaserror+ -platform:x64 -target:winexe $refs "-out:$OutputPath" "$PSScriptRoot/DaybreakShell.cs" "$PSScriptRoot/../Services/ReplacementRules.cs"
if ($LASTEXITCODE -ne 0) { throw 'Independent launcher build failed.' }
