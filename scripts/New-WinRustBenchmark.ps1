#requires -Version 7.3
# Build a standalone Rust SOURCE file only. No Cargo, services, plugins,
# Windows integration, disk indexing, upstream executables or build scripts.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $OutputPath,
    # Optional checkout containing exact upstream bytes (no CRLF conversion).
    [string] $SourceRoot
)

$ErrorActionPreference = 'Stop'
$commit = 'b2ee254914cfebaad4c1947e008626592fca28b8' # HuhDept/WinRust v0.9.0
$path = [IO.Path]::GetFullPath($OutputPath, (Get-Location).Path)
if ([IO.Path]::GetExtension($path) -ne '.rs') { throw 'Choose a new .rs file.' }
if (Test-Path -LiteralPath $path) { throw 'Choose an unused output path.' }
if ($SourceRoot) { $SourceRoot = (Resolve-Path -LiteralPath $SourceRoot).Path }

function Read-PinnedSource([string] $File, [string] $Sha256) {
    if ($SourceRoot) {
        $bytes = [IO.File]::ReadAllBytes((Join-Path $SourceRoot $File))
    } else {
        $url = "https://raw.githubusercontent.com/HuhDept/WinRust/$commit/$File"
        $response = Invoke-WebRequest -Uri $url -MaximumRedirection 0 -TimeoutSec 30
        $bytes = $response.RawContentStream.ToArray()
    }
    $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
    if ($digest -cne $Sha256) { throw "Unexpected upstream bytes in $File." }
    [Text.UTF8Encoding]::new($false, $true).GetString($bytes).Split("`n")
}

$license = Read-PinnedSource 'LICENSE-MIT' '630C5CCCEFD2CAA9BA80491E656994311E636FA7A9CABEDCC904B56A2A80AEF3'
$index = Read-PinnedSource 'plugins/rust-search/src/index.rs' 'DAE33CC1FEF971BF709D5FFB5D924AC828D31BA5CCFDF178C9ED200EC612215D'
$query = Read-PinnedSource 'plugins/rust-search/src/search.rs' 'D8E92B55DBC0BAC1CC38145443EC69BDB4993E62252CFAD14182274403C9DAD9'
$main = Read-PinnedSource 'plugins/rust-search/src/main.rs' 'EC512CCCDC529CA66A72ADA5DB052F07DDF76A1E0B7AE3A49481A8A862177A0D'
$common = Read-PinnedSource 'common/src/search/mod.rs' 'DF029DAAD1AF8AFBCBD281D1A3FA89CD9207E05F2F6A1ACCA83FA2A5B108B4EB'
$rules = Read-PinnedSource 'common/src/search/rules.rs' '964AC78966686B1332CFB48DEF99B543A11D7F3F24083E9E6F85D93287D827E8'

# Exact byte-verified excerpts. Drop only module wiring, unrelated I/O and tests.
# PowerShell uses zero-based inclusive array ranges. The upstream line numbers
# below are one-based. The generated file carries the upstream MIT notice.
$source = @(
    "// HuhDept/WinRust v0.9.0 ($commit)"
    $license | ForEach-Object { "// $_" }
    '#![allow(dead_code)]'
    'use std::mem::size_of;'
    '// plugins/rust-search/src/index.rs, lines 5–263'
    $index[4..262]
    '// common/src/search/mod.rs, lines 20–21, 108–153'
    $common[19..20]
    $common[107..152]
    '// common/src/search/rules.rs, lines 4–43'
    $rules[3..42]
    '// plugins/rust-search/src/main.rs, lines 176–178'
    $main[175..177]
    '// plugins/rust-search/src/search.rs, lines 3–146'
    $query[2..145]
    [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'winrust-benchmark.rs'))
) -join "`n"

$stream = [IO.File]::Open($path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
try { $stream.Write([Text.Encoding]::UTF8.GetBytes($source)) } finally { $stream.Dispose() }
Get-FileHash -LiteralPath $path -Algorithm SHA256
