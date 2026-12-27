#requires -Version 7.3
# Build and test the local, dependency-free filename matcher. The desktop app
# and the offline checks both embed this exact DLL via -p:NativeSearchPath.
[CmdletBinding()]
param([string] $OutputDirectory = (Join-Path $PSScriptRoot '../obj/native-search'))

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$output = [IO.Path]::GetFullPath($OutputDirectory, (Get-Location).Path)
$null = New-Item -ItemType Directory -Force -Path $output
$dll = Join-Path $output 'daybreak_search.dll'
$tests = Join-Path $output 'daybreak_search_tests.exe'

$compiler = rustc -vV
if ($compiler -cnotcontains 'release: 1.101.0') { throw 'Use Rust 1.101.0 for the native search build.' }
$options = @('--edition=2021', '--crate-name=daybreak_search', '-O', '-Dwarnings')
if ($compiler -ccontains 'host: x86_64-pc-windows-msvc') {
    $options += @('-Ctarget-feature=+crt-static', '-Clink-arg=/Brepro')
} elseif ($compiler -ccontains 'host: x86_64-pc-windows-gnu') {
    $options += '-Clink-arg=-Wl,--no-insert-timestamp'
} else {
    throw 'Use a Windows x64 Rust toolchain.'
}

# Keep build paths and transient release staging IDs out of the native code.
Push-Location -LiteralPath (Join-Path $PSScriptRoot '..')
try {
    rustc @options --test native/search.rs -o $tests
    & $tests
    rustc @options --crate-type=cdylib -Cpanic=abort -Cstrip=symbols -Clto -Ccodegen-units=1 native/search.rs -o $dll
    Write-Output "Native search SHA256 $((Get-FileHash -LiteralPath $dll).Hash)"
} finally {
    Pop-Location
}
