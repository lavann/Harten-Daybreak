#requires -Version 7.3
[CmdletBinding()]
param([string]$OutputDirectory = (Join-Path $PSScriptRoot '../obj/native-recovery'))
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$out=[IO.Path]::GetFullPath($OutputDirectory,(Get-Location).Path)
$null=New-Item -ItemType Directory -Force -Path $out
$compiler=rustc -vV
if($compiler -cnotcontains 'release: 1.101.0'){throw 'Use Rust 1.101.0 for the recovery build.'}
$options=@('--edition=2021','-Dwarnings')
if($compiler -ccontains 'host: x86_64-pc-windows-msvc'){
    $options+=@('-Ctarget-feature=+crt-static','-Clink-arg=/Brepro')
}elseif($compiler -ccontains 'host: x86_64-pc-windows-gnu'){
    $options+='-Clink-arg=-Wl,--no-insert-timestamp'
}else{throw 'Use a Windows x64 Rust toolchain.'}
Push-Location -LiteralPath (Join-Path $PSScriptRoot '..')
try {
    foreach($component in 'guard','shell'){
        $tests=Join-Path $out "$component-tests.exe"
        $file=if($component -eq 'guard'){'Daybreak.Guard.exe'}else{'Daybreak.Shell.exe'}
        $exe=Join-Path $out $file
        rustc @options --test "native/$component.rs" -o $tests
        & $tests
        if($LASTEXITCODE -ne 0){throw "$component tests failed."}
        rustc @options -Copt-level=s -Cpanic=abort -Cstrip=symbols -Clto -Ccodegen-units=1 "native/$component.rs" -o $exe
        if((Get-Item -LiteralPath $exe).Length -gt 1MB){throw "Oversized recovery image $file"}
        $p=Start-Process -FilePath $exe -WindowStyle Hidden -ArgumentList '--invalid' -PassThru
        $expected=if($component -eq 'guard'){20}else{2}
        if(!$p.WaitForExit(5000) -or $p.ExitCode -ne $expected){throw "$file failed its invalid launch check"}
        "$file SHA256 $((Get-FileHash -LiteralPath $exe).Hash)"
    }
} finally { Pop-Location }
