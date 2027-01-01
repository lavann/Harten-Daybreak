#requires -Version 7.3
# Offline release tests. The only Git writes are to a new disposable repository.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
. "$PSScriptRoot/Release-GitHub.ps1"

function Assert-Check($Condition, [string] $Message) {
    if (!$Condition) { throw $Message }
}

function Assert-Rejected([scriptblock] $Action, [string] $Expected) {
    try { & $Action | Out-Null } catch {
        if ($_.Exception.Message -match $Expected) { return }
        throw
    }
    throw "Expected failure matching $Expected"
}

$fixture = [IO.Directory]::CreateTempSubdirectory('daybreak-release-')
$root = $fixture.FullName
try {
    $check = Join-Path $root 'scripts/Test-Changelog.ps1'
    $project = Join-Path $root 'Daybreak.csproj'
    $log = Join-Path $root 'CHANGELOG.md'
    $notes = Join-Path $root 'notes.md'
    $assets = Join-Path $root 'assets'
    New-Item -ItemType Directory -Path "$root/scripts", $assets | Out-Null
    Copy-Item -LiteralPath "$PSScriptRoot/Test-Changelog.ps1" -Destination $check
    git -C $root init -q -b main
    $xml = '<Project><PropertyGroup><Version>1.0.0</Version></PropertyGroup></Project>'
    $previous = "## 1.0.0 - 2026-01-01`n`n### Added`n`n- Original feature."
    $xml | Set-Content $project
    "## Unreleased`n`n$previous" | Set-Content $log
    git -C $root add .
    git -C $root -c user.name=Fixture -c user.email=fixture@example.invalid commit -qm Initial
    $before = git -C $root rev-parse HEAD
    Assert-Check (!(& $check -BaseRevision $before -PassThru).Bumped) 'Same version triggered a release.'
    $xml.Replace('1.0.0', '1.0.1') | Set-Content $project
    Assert-Rejected { & $check -BaseRevision $before } 'newest dated entry'
    $expectedNotes = "### Fixed`n`n- Restore the window’s position."
    "## Unreleased`n`n### Added`n`n- Future change.`n`n## 1.0.1 - 2026-02-01`n`n$expectedNotes`n`n$previous" | Set-Content $log
    git -C $root add .
    git -C $root -c user.name=Fixture -c user.email=fixture@example.invalid commit -qm Bump
    $sha = git -C $root rev-parse HEAD
    $plan = & $check -BaseRevision $before -ReleaseTag v1.0.1 -NotesPath $notes -PassThru
    Assert-Check ($plan.Bumped -and $plan.Version -eq '1.0.1') 'Missed the version bump.'
    Assert-Check ((Get-Content $notes -Raw).Trim() -ceq $expectedNotes) 'Wrong changelog section.'
    Assert-Rejected { & $check -ReleaseTag v1.0.2 } 'Expected the release tag'
    Assert-Check (!(& $check -BaseRevision ('0' * 40) -PassThru).Bumped) 'A new branch cannot establish a bump.'

    foreach ($name in 'Daybreak.exe', 'Daybreak.zip', 'Daybreak.msi', 'SHA256SUMS.txt') {
        Set-Content -LiteralPath (Join-Path $assets $name) -Value "Fixture $name"
    }
    $state = @{ Writes = 0; Tags = 0; Drafts = 0; FailUpload = $true; Newest = 'v1.1.0' }
    $mock = {
        param($Method, $Route, $Payload, $File)
        if ($Method -ne 'GET') { $state.Writes++ }
        switch -Wildcard ("$Method $Route") {
            'GET releases?per_page=*' { if ($state.Release) { $state.Release }; return }
            'GET git/ref/tags/v1.0.1' { return $state.Ref }
            'POST git/tags' {
                $state.Tags++
                Assert-Check ($Payload.object -ceq $sha -and $Payload.type -ceq 'commit') 'Unexpected tag target.'
                $state.Annotation = @{ object = @{ sha = $Payload.object; type = 'commit' } }
                return @{ sha = ('f' * 40) }
            }
            'POST git/refs' {
                Assert-Check ($Payload.ref -ceq 'refs/tags/v1.0.1') 'Unexpected tag name.'
                $state.Ref = @{ object = @{ sha = $Payload.sha; type = 'tag' } }
                return $state.Ref
            }
            'GET git/tags/*' { return $state.Annotation }
            'POST releases' {
                $state.Drafts++
                Assert-Check ($Payload.draft -and $Payload.body -ceq $expectedNotes) 'Draft must use changelog notes.'
                $state.Release = $Payload + @{ id = 1; assets = @(); prerelease = $false }
                return $state.Release
            }
            'POST releases/1/assets?name=*' {
                if ($state.FailUpload -and $state.Release.assets.Count -eq 1) { throw 'Interrupted upload' }
                $hash = (Get-FileHash -LiteralPath $File).Hash.ToLowerInvariant()
                $state.Release.assets += @{ name = [IO.Path]::GetFileName($File); state = 'uploaded'; digest = "sha256:$hash" }
                return
            }
            'GET releases/1' { return $state.Release }
            'GET releases/latest' { if ($state.Newest) { @{ tag_name = $state.Newest } }; return }
            'PATCH releases/1' {
                Assert-Check ($state.Release.assets.Count -eq 4 -and !$Payload.draft) 'Unexpected publication.'
                $state.Latest = $Payload.make_latest
                $state.Release.draft = $false
                $state.Release.published_at = '2026-02-01'
                return $state.Release
            }
            default { throw "Unexpected request $Method $Route" }
        }
    }
    $publish = { Publish-DaybreakVersion -Version $plan.Version -Commit $sha -Notes $expectedNotes -Assets $assets -Api $mock }
    Assert-Rejected $publish 'Interrupted upload'
    Assert-Check ($state.Release.draft -and $state.Release.assets.Count -eq 1) 'Interrupted release must remain a draft.'
    $state.FailUpload = $false
    $state.Release.target_commitish = 'main'
    $first = $state.Release.assets[0]
    $valid = $first.digest
    $first.digest = 'incorrect'
    Assert-Rejected $publish 'mismatched asset'
    $first.digest = $valid
    & $publish | Out-Null
    Assert-Check ($state.Latest -ceq 'false' -and $state.Tags -eq 1 -and $state.Drafts -eq 1) 'Retry duplicated a release or displaced a newer Latest.'
    $writes = $state.Writes
    & $publish | Out-Null
    Assert-Check ($state.Writes -eq $writes) 'Published release was overwritten.'
    $first.digest = 'wrong-after-publication'
    Assert-Rejected $publish 'mismatched asset'
    $first.digest = $valid
    Assert-Check ($state.Writes -eq $writes) 'Published assets were overwritten.'
    $state.Annotation.object.sha = 'a' * 40
    Assert-Rejected $publish 'points elsewhere'
    Assert-Check ($state.Writes -eq $writes) 'Conflicting tag was overwritten.'
    $state = @{ Writes = 0; Tags = 0; Drafts = 0; Newest = 'v1.0.0' }
    & $publish | Out-Null
    Assert-Check ($state.Latest -ceq 'true' -and !$state.Release.draft) 'New release failed to become Latest.'
    Write-Output 'Offline version, notes, tag, draft, integrity, retry and publication checks passed.'
} finally {
    if ((Resolve-Path -LiteralPath $root).Path -eq $root -and
        $fixture.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        $fixture.Name -like 'daybreak-release-*') {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
