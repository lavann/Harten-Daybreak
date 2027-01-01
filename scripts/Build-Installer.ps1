#requires -Version 7.3
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][string]$OutputPath,
    [string]$WixPath
)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$exe=(Get-Item -LiteralPath $Executable).FullName
$dest=[IO.Path]::GetFullPath($OutputPath,$pwd.Path)
if (Test-Path -LiteralPath $dest) {throw 'Choose an unused MSI output path.'}
$build=[IO.Directory]::CreateTempSubdirectory('DaybreakWix-').FullName
if(!$WixPath) {
    $tools=Join-Path $build 'tools'
    dotnet tool install wix --version 5.0.2 --tool-path $tools --allow-roll-forward
    $WixPath=Join-Path $tools 'wix.exe'
}
& $WixPath build "$PSScriptRoot/Daybreak.wxs" -arch x64 -d "ProductVersion=$Version" -d "DesktopExe=$exe" -d "LicensePath=$PSScriptRoot/../LICENSE" -intermediateFolder "$build/obj" -pdbtype none -o $dest
if(!(Test-Path -LiteralPath $dest)){throw 'No MSI output.'}
