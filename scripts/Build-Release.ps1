#requires -Version 7.3
# Publish from a committed tree in an isolated directory. Never change the checkout
# or run a normal desktop session. Publication to GitHub is a separate step.
[CmdletBinding()]
param(
    [string] $Revision = 'HEAD',
    [string] $OutputRoot = (Join-Path $PSScriptRoot '../artifacts/releases'),
    [string] $NuGetConfig
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$commit = git -C $repo rev-parse --verify --end-of-options "$Revision^{commit}"
if ($commit -notmatch '^[a-f0-9]{40}$') { throw 'Expected a Git commit.' }
$project = [xml]((git -C $repo show "$commit`:Daybreak.csproj") -join "`n")
$versions = $project.SelectNodes('/Project/PropertyGroup/Version')
if ($versions.Count -ne 1) { throw 'Daybreak must declare exactly one version.' }
$version = $versions[0].InnerText
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid Daybreak version.' }
if ((dotnet --version) -notmatch '^10\.') { throw 'Use the .NET 10 SDK to produce release builds.' }

$root = [IO.Path]::GetFullPath($OutputRoot, (Get-Location).Path)
$stage = Join-Path $root "v$version"
if (Test-Path -LiteralPath $stage) { throw "Use a clean output directory. $stage already exists." }
# WPF globs source files under the checkout. Keep extracted code under
# obj so later development builds cannot compile the release copy.
$src = Join-Path $repo ("obj/releases/" + [guid]::NewGuid().ToString('N'))
$pub = Join-Path $stage 'publish'
$assets = Join-Path $stage 'assets'
$null = New-Item -ItemType Directory -Path $src, $assets -Force
$archive = "$src.zip"
git -C $repo archive --format=zip "--output=$archive" $commit
[IO.Compression.ZipFile]::ExtractToDirectory($archive, $src)
$native = Join-Path $stage 'native'
& (Join-Path $src 'scripts/Build-NativeSearch.ps1') -OutputDirectory $native
& (Join-Path $src 'scripts/Build-Recovery.ps1') -OutputDirectory $native
$options = @('-c', 'Release', '-warnaserror', '-p:UseSharedCompilation=false', "-p:SourceRevisionId=$commit")
$options += "-p:NativeSearchPath=$native/daybreak_search.dll"
$options += "-p:NativeGuardPath=$native/Daybreak.Guard.exe"
if ($NuGetConfig) { $options += @('--configfile', (Resolve-Path -LiteralPath $NuGetConfig).Path) }
dotnet build (Join-Path $src 'tests/Checks.csproj') @options
$prior = $env:DAYBREAK_REQUIRE_NATIVE
try {
    $env:DAYBREAK_REQUIRE_NATIVE = '1'
    dotnet (Join-Path $src 'tests/bin/Release/net10.0-windows/Checks.dll') --compare-search
} finally {
    $env:DAYBREAK_REQUIRE_NATIVE = $prior
}
dotnet publish (Join-Path $src 'Daybreak.csproj') @options -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:EnableSingleFileAnalyzer=false -o $pub

$exe = Join-Path $pub 'Harten.Daybreak.exe'
$info = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
if ($info.FileVersion -ne "$version.0" -or $info.ProductVersion -ne "$version+$commit") {
    throw "Unexpected executable metadata $($info.FileVersion) / $($info.ProductVersion)."
}
$preview = Join-Path $stage 'preview.png'
$render = Start-Process -FilePath $exe -WorkingDirectory $stage -WindowStyle Hidden -PassThru `
    -ArgumentList '--render','preview.png'
if (!$render.WaitForExit(45000) -or $render.ExitCode -ne 0 -or !(Test-Path -LiteralPath $preview) -or
    (Get-Item -LiteralPath $preview).Length -lt 10000) { throw 'Preview smoke test failed.' }

$base = "Harten.Daybreak-v$version-win-x64"
Copy-Item -LiteralPath $exe -Destination (Join-Path $assets "$base.exe")
$portable = Join-Path $stage 'portable'
$null = New-Item -ItemType Directory -Path $portable
Copy-Item -LiteralPath $exe -Destination $portable
Copy-Item -LiteralPath (Join-Path $native 'Daybreak.Shell.exe') -Destination $portable
Copy-Item -LiteralPath (Join-Path $src 'scripts/Set-DaybreakShell.ps1') -Destination $portable
Copy-Item -LiteralPath (Join-Path $src 'docs/replacement.md') -Destination $portable
& (Join-Path $src 'extensions/vscode/Pack.ps1') -OutputPath (Join-Path $portable 'Harten.Daybreak.Code.vsix')
Copy-Item -LiteralPath (Join-Path $src 'LICENSE') -Destination (Join-Path $portable 'LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $src 'Assets/README.md') -Destination (Join-Path $portable 'Artwork.md')
@"
Harten Daybreak $version for Windows 11 x64
Source commit $commit

Install the .NET 10 Desktop Runtime for Windows x64, then run Harten.Daybreak.exe.
The app is unsigned. No installation of Daybreak is required.
Optional VS Code activity: install Harten.Daybreak.Code.vsix using Extensions > Install from VSIX.
Open Agent Activity in Daybreak and choose your sources.

Optional Explorer replacement is for a separate Windows 11 VM test account.
Read replacement.md first. Keep the extracted folder in place and disable
the per-user policy before moving it. The regular app leaves sign-in alone.

Exit Daybreak before switching versions. Before a downgrade, back up
%LOCALAPPDATA%\Harten\Daybreak privately. Older versions may drop newer settings.
The original app source contains the full README and artwork source files.
"@ | Set-Content -LiteralPath (Join-Path $portable 'Readme.txt') -Encoding utf8NoBOM
# Stable entry order and timestamps keep retries of the same build comparable.
$timestamp = [DateTimeOffset]::FromUnixTimeSeconds([long](git -C $repo show -s --format=%ct $commit))
$zip = [IO.Compression.ZipFile]::Open((Join-Path $assets "$base.zip"), [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in (Get-ChildItem -LiteralPath $portable -File | Sort-Object Name)) {
        $entry = $zip.CreateEntry($file.Name)
        $entry.LastWriteTime = $timestamp
        $inputStream = $file.OpenRead()
        try {
            $outputStream = $entry.Open()
            try { $inputStream.CopyTo($outputStream) } finally { $outputStream.Dispose() }
        } finally { $inputStream.Dispose() }
    }
} finally { $zip.Dispose() }
& (Join-Path $src 'scripts/Build-Installer.ps1') -Executable $exe -Version $version -OutputPath (Join-Path $assets "$base.msi")
foreach ($name in "$base.exe", "$base.zip", "$base.msi") {
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $assets $name)).Hash.ToLowerInvariant()
    "$hash  $name" | Add-Content -LiteralPath (Join-Path $assets 'SHA256SUMS.txt') -Encoding ascii
}
& (Join-Path $PSScriptRoot 'Test-ReleaseAssets.ps1') -AssetDirectory $assets -Version $version -Commit $commit
Write-Output "Verified v$version ($commit). Release assets in $assets."
