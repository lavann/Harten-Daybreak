#requires -Version 7.3
# Read-only checks for the framework-dependent release produced by Build-Release.ps1.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $AssetDirectory,
    [Parameter(Mandatory)] [ValidatePattern('\A(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){2}\z')] [string] $Version,
    [Parameter(Mandatory)] [ValidatePattern('\A[0-9a-fA-F]{40}\z')] [string] $Commit
)

$ErrorActionPreference = 'Stop'
$Commit = $Commit.ToLowerInvariant()
$base = "Harten.Daybreak-v$Version-win-x64"
$directory = Get-Item -Force -LiteralPath $AssetDirectory
if ($directory -isnot [IO.DirectoryInfo] -or $directory.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
    throw 'Provide a regular directory of release assets.'
}

# Ordinal sets reject duplicates, changes of case, and extra paths or directories.
$expected = [Collections.Generic.HashSet[string]]::new(
    [string[]]@("$base.exe", "$base.zip", "$base.msi", 'SHA256SUMS.txt'), [StringComparer]::Ordinal)
foreach ($file in $directory.GetFileSystemInfos()) {
    if (!$expected.Remove($file.Name) -or $file -isnot [IO.FileInfo] -or
        $file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or $file.Length -eq 0) {
        throw "Unexpected or invalid release asset $($file.Name)."
    }
}
if ($expected.Count) { throw "Missing release assets $($expected -join ', ')." }

$exe = Join-Path $directory.FullName "$base.exe"
$zip = Join-Path $directory.FullName "$base.zip"
$manifest = Join-Path $directory.FullName 'SHA256SUMS.txt'
if ([IO.FileInfo]::new($manifest).Length -gt 1024) { throw 'Oversized SHA256SUMS.txt.' }
$exeHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $exe).Hash.ToLowerInvariant()
$zipHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash.ToLowerInvariant()
$lines = [IO.File]::ReadAllLines($manifest)
$msi=Join-Path $directory.FullName "$base.msi"
$msiHash=(Get-FileHash -Algorithm SHA256 -LiteralPath $msi).Hash.ToLowerInvariant()
if ($lines.Length -ne 3 -or !$lines.Contains("$msiHash  $base.msi") -or !$lines.Contains("$exeHash  $base.exe") -or !$lines.Contains("$zipHash  $base.zip")) {
    throw 'SHA256SUMS.txt must contain exactly the three matching release checksums.'
}

$info = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
if ($info.FileVersion -cne "$Version.0" -or $info.ProductVersion -cne "$Version+$Commit") {
    throw "Unexpected executable version $($info.FileVersion) / $($info.ProductVersion)."
}

$expected = [Collections.Generic.HashSet[string]]::new(
    [string[]]@('Harten.Daybreak.exe', 'Readme.txt', 'LICENSE.txt', 'Artwork.md'), [StringComparer]::Ordinal)
if ([version]$Version -ge [version]'2.10.0') { $null = $expected.Add('Harten.Daybreak.Code.vsix') }
if ([version]$Version -ge [version]'3.0.0') {
    $expected.UnionWith([string[]]@('Daybreak.Shell.exe','Set-DaybreakShell.ps1','replacement.md'))
}
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    foreach ($entry in $archive.Entries) {
        $name = $entry.FullName
        $kind = ($entry.ExternalAttributes -shr 16) -band 0xf000
        if (!$expected.Remove($name) -or $entry.Length -le 0 -or $kind -notin 0, 0x8000 -or
            ($entry.ExternalAttributes -band 0x410)) {
            throw "Unexpected or invalid ZIP entry $name."
        }
        $stream = $entry.Open()
        try {
            if ($name -ceq 'Harten.Daybreak.exe') {
                if ($entry.Length -ne [IO.FileInfo]::new($exe).Length -or
                    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) -ne $exeHash) {
                    throw 'The packaged executable differs from the standalone download.'
                }
            } elseif ($name -ceq 'Daybreak.Shell.exe') {
                if ($entry.Length -lt 4096 -or $entry.Length -gt 1MB -or $stream.ReadByte() -ne 77 -or $stream.ReadByte() -ne 90) {
                    throw 'Invalid shell launcher.'
                }
            } elseif ($name -in 'Set-DaybreakShell.ps1','replacement.md') {
                $source = if ($name -eq 'replacement.md') { "$PSScriptRoot/../docs/replacement.md" } else { "$PSScriptRoot/$name" }
                if ($entry.Length -gt 128KB) { throw 'Oversized shell setup file.' }
                $reader = [IO.StreamReader]::new($stream)
                try { $body = $reader.ReadToEnd() } finally { $reader.Dispose() }
                if ($body.Replace("`r`n","`n") -cne [IO.File]::ReadAllText($source).Replace("`r`n","`n")) {
                    throw "Shell setup file mismatch $name."
                }
            } elseif ($name -ceq 'Harten.Daybreak.Code.vsix') {
                if ($entry.Length -gt 1MB) { throw 'Unexpected extension size.' }
                $memory = [IO.MemoryStream]::new()
                try {
                    $stream.CopyTo($memory)
                    $memory.Position = 0
                    $vsix = [IO.Compression.ZipArchive]::new($memory,[IO.Compression.ZipArchiveMode]::Read)
                    try {
                        $contents = [Collections.Generic.HashSet[string]]::new([string[]]@(
                            '[Content_Types].xml','extension.vsixmanifest','extension/package.json','extension/extension.js',
                            'extension/README.md','extension/LICENSE.txt'), [StringComparer]::Ordinal)
                        foreach ($part in $vsix.Entries) {
                            if (!$contents.Remove($part.FullName) -or $part.Length -le 0 -or $part.Length -gt 512KB) {
                                throw 'Unexpected extension contents.'
                            }
                            if ($part.FullName -ceq 'extension/package.json') {
                                $reader = [IO.StreamReader]::new($part.Open())
                                try { $package = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
                                if ($package.publisher -cne 'harten' -or $package.name -cne 'daybreak-activity' -or
                                    $package.main -cne './extension.js') { throw 'Unexpected VS Code extension identity.' }
                            }
                        }
                        if ($contents.Count) { throw 'Incomplete VS Code extension.' }
                    } finally { $vsix.Dispose() }
                } finally { $memory.Dispose() }
            } else {
                if ($entry.Length -gt 1MB) { throw "Oversized ZIP document $name." }
                $reader = [IO.StreamReader]::new($stream)
                try { $first = $reader.ReadLine(); $second = $reader.ReadLine() } finally { $reader.Dispose() }
                if (($name -ceq 'Readme.txt' -and ($first -cne "Harten Daybreak $Version for Windows 11 x64" -or
                    $second -cne "Source commit $Commit")) -or
                    ($name -ceq 'LICENSE.txt' -and $first -cne 'MIT License') -or
                    ($name -ceq 'Artwork.md' -and $first -cne '# Harten Daybreak artwork')) {
                    throw "Unexpected content in ZIP document $name."
                }
            }
        } finally { $stream.Dispose() }
    }
    if ($expected.Count) { throw "Missing ZIP entries $($expected -join ', ')." }
} finally { $archive.Dispose() }

Write-Output "Verified release assets for v$Version ($Commit)."
