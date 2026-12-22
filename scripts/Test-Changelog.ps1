#requires -Version 7.3
[CmdletBinding()]
param(
    [string] $BaseRevision = 'HEAD',
    [string] $ReleaseTag,
    [string] $NotesPath,
    [switch] $PassThru
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$semver = '(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)'

function Get-ProjectVersion([string] $XmlText) {
    $nodes = ([xml]$XmlText).SelectNodes('/Project/PropertyGroup/Version')
    if ($nodes.Count -ne 1 -or $nodes[0].InnerText -notmatch "^$semver$") {
        throw 'Daybreak.csproj must declare one numeric major.minor.patch Version.'
    }
    return $nodes[0].InnerText
}

function Read-ReleaseLog([string] $Text) {
    $sections = [ordered]@{}
    $heading = $null
    $category = $null
    $previous = $null
    $date = [datetime]::MaxValue
    $lines = ($Text -replace '(?s)<!--.*?-->', '') -split '\r?\n'
    foreach ($line in $lines) {
        if ($line -match '^##\s') {
            if (!$sections.Count -and $line -ceq '## Unreleased') {
                $heading = 'Unreleased'
            } elseif ($sections.Count -and $line -cmatch "^## ($semver) - (\d{4}-\d{2}-\d{2})$") {
                $heading = $Matches[1]
                $day = [datetime]::ParseExact($Matches[2], 'yyyy-MM-dd', [cultureinfo]::InvariantCulture)
                if (($previous -and [version]$heading -ge $previous) -or $day -gt $date) {
                    throw "Release versions must be unique and listed newest first. Check $heading."
                }
                $previous = [version]$heading
                $date = $day
            } else {
                throw "Use '## Unreleased' first, then '## 1.2.3 - yyyy-MM-dd'. Check '$line'."
            }
            $sections[$heading] = @{ Bullets = @(); Lines = @() }
            $category = $null
        } elseif ($heading) {
            $sections[$heading].Lines += $line
            if ($line -cmatch '^### (Added|Changed|Fixed|Deprecated|Removed|Security)$') {
                $category = $Matches[1]
            } elseif ($line -match '^###\s') {
                throw "Unknown changelog category in $heading. Check '$line'."
            } elseif ($line -match '^- (.*)$') {
                $bullet = ($Matches[1].Trim() -replace '\s+', ' ')
                if (!$category -or $bullet -notmatch '\p{L}' -or $bullet -match '^(todo|tbd|none|placeholder|n/a)\W*$') {
                    throw "Add a descriptive bullet under a change category in $heading."
                }
                $sections[$heading].Bullets += $bullet
            }
        }
    }
    if ($sections.Count -lt 2) { throw 'CHANGELOG.md needs Unreleased and at least one dated version.' }
    foreach ($number in $sections.Keys) {
        if ($number -ne 'Unreleased' -and !$sections[$number].Bullets.Count) {
            throw "Add change notes for $number."
        }
    }
    return $sections
}

$version = Get-ProjectVersion (Get-Content -Raw -LiteralPath (Join-Path $repo 'Daybreak.csproj'))
$log = Read-ReleaseLog (Get-Content -Raw -LiteralPath (Join-Path $repo 'CHANGELOG.md'))
if (@($log.Keys)[1] -ne $version) {
    throw "The newest dated entry in CHANGELOG.md must match Daybreak.csproj version $version."
}
if ($ReleaseTag -and $ReleaseTag -cne "v$version") { throw "Expected the release tag v$version." }

# CI checks the PR merge result against the base, or an entire push against
# its previous tip. Local comparisons include staged and unstaged edits.
$bumped = $false
if ($BaseRevision -and $BaseRevision -notmatch '^0+$') {
    $base = git -C $repo rev-parse --verify --end-of-options "$BaseRevision^{commit}"
    $oldVersion = Get-ProjectVersion ((git -C $repo show "$base`:Daybreak.csproj") -join "`n")
    if ([version]$version -lt [version]$oldVersion) { throw 'The project version cannot move backwards.' }
    $bumped = [version]$version -gt [version]$oldVersion
    if (git -C $repo ls-tree --name-only $base -- CHANGELOG.md) {
        $old = Read-ReleaseLog ((git -C $repo show "$base`:CHANGELOG.md") -join "`n")
        foreach ($number in $old.Keys) {
            if (!$log.Contains($number)) { throw "Missing historical entry for $number." }
        }
        if ($version -eq $oldVersion) {
            $files = @(git -C $repo diff --name-only --no-renames $base --)
            $files += @(git -C $repo ls-files --others --exclude-standard)
            $product = $files | Where-Object { $_ -notmatch '^(tests|docs|scripts|\.github)/' -and
                ($_ -match '\.(cs|csproj|xaml|props|targets|manifest)$' -or $_ -match '^Assets/.*\.(png|ico)$') }
            $newNotes = @($log.Unreleased.Bullets | Where-Object { $_ -notin $old.Unreleased.Bullets })
            if ($product -and !$newNotes.Count) {
                throw 'Describe the app change under ## Unreleased in CHANGELOG.md, or bump the version with a dated entry.'
            }
        }
    }
    # A batch of commits may include more than one version bump.
    foreach ($sha in (git -C $repo log --format=%H "$base..HEAD" -- Daybreak.csproj)) {
        $number = Get-ProjectVersion ((git -C $repo show "$sha`:Daybreak.csproj") -join "`n")
        if (!$log.Contains($number)) { throw "Missing entry for intermediate version $number." }
    }
}

if ($NotesPath) {
    if (!$ReleaseTag) { throw 'Specify -ReleaseTag vX.Y.Z when exporting release notes.' }
    if (Test-Path -LiteralPath $NotesPath) { throw 'Choose an unused release notes filename.' }
    ($log[$version].Lines -join "`n").Trim() | Set-Content -LiteralPath $NotesPath -Encoding utf8NoBOM
}
if ($PassThru) {
    [pscustomobject]@{ Version = $version; Bumped = $bumped }
} else {
    Write-Output "Changelog verified for v$version."
}
