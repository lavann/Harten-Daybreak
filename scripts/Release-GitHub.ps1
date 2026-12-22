# GitHub operations use an injected transport so the same code can run against
# a disposable offline fixture. All routes are relative to the current repository.
function Publish-DaybreakVersion {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)] [string] $Version,
        [Parameter(Mandatory)] [string] $Commit,
        [Parameter(Mandatory)] [string] $Notes,
        [Parameter(Mandatory)] [string] $Assets,
        [Parameter(Mandatory)] [scriptblock] $Api
    )
    $ErrorActionPreference = 'Stop'
    $tag = "v$Version"
    $title = "Harten Daybreak $tag"
    $hashes = @{}
    foreach ($file in (Get-ChildItem -LiteralPath $Assets -File)) {
        $hashes[$file.Name] = 'sha256:' + (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    if ($hashes.Count -ne 3) { throw 'Expected exactly three verified release assets.' }

    function Test-TagTarget {
        $ref = & $Api GET "git/ref/tags/$tag"
        if (!$ref) { return $false }
        $target = $ref.object
        if ($target.type -eq 'tag') {
            $annotation = & $Api GET "git/tags/$($target.sha)"
            $target = $annotation.object
        }
        if ($target.type -ne 'commit' -or $target.sha -cne $Commit) {
            throw "Existing tag $tag points elsewhere. Refusing to move it."
        }
        return $true
    }

    function Assert-ReleaseAssets($Release, [switch] $Complete) {
        $seen = @{}
        foreach ($asset in $Release.assets) {
            if ($asset.name -cnotin $hashes.Keys -or $seen.ContainsKey($asset.name) -or
                $asset.state -ne 'uploaded' -or $asset.digest -ne $hashes[$asset.name]) {
                throw "Unexpected or mismatched asset for $tag. No files will be replaced."
            }
            $seen[$asset.name] = $true
        }
        if ($Complete -and $seen.Count -ne $hashes.Count) { throw "Incomplete asset set for $tag." }
    }

    function Assert-ReleaseIdentity($Release) {
        # GitHub can report the default branch when the tag already exists.
        # Test-TagTarget checks the commit the remote tag actually resolves to.
        if (!$Release.id -or $Release.tag_name -cne $tag -or $Release.target_commitish -cnotin $Commit, 'main' -or
            $Release.prerelease -or $Release.name -cne $title -or
            ($Release.body -replace '\r\n', "`n").Trim() -cne ($Notes -replace '\r\n', "`n").Trim()) {
            throw "Conflicting GitHub Release for $tag. Check the target commit and notes."
        }
    }

    # Include drafts. The public release-by-tag endpoint can miss an interrupted upload.
    $existing = @()
    for ($page = 1; ; $page++) {
        $batch = @(& $Api GET "releases?per_page=100&page=$page")
        $existing += @($batch | Where-Object tag_name -ceq $tag)
        if ($batch.Count -lt 100) { break }
    }
    if ($existing.Count -gt 1) { throw "Multiple releases use $tag." }
    $release = $existing[0]
    $tagExists = Test-TagTarget
    if ($release) {
        if (!$tagExists) { throw "Release $tag has no matching tag." }
        Assert-ReleaseIdentity $release
        if (!$release.draft) {
            Assert-ReleaseAssets $release -Complete
            Write-Output "$tag is already published at $Commit. Leaving it unchanged."
            return
        }
        Assert-ReleaseAssets $release
    }
    if (!$tagExists) {
        $object = & $Api POST 'git/tags' @{ tag = $tag; message = $title; object = $Commit; type = 'commit' }
        if ($object.sha -notmatch '^[a-f0-9]{40}$') { throw 'GitHub did not return an annotated tag object.' }
        $null = & $Api POST 'git/refs' @{ ref = "refs/tags/$tag"; sha = $object.sha }
        if (!(Test-TagTarget)) { throw "Could not verify $tag." }
    }
    if (!$release) {
        $release = & $Api POST 'releases' @{
            tag_name = $tag; target_commitish = $Commit; name = $title; body = $Notes; draft = $true
        }
        Assert-ReleaseIdentity $release
        if (!$release.draft) { throw 'Expected a release draft.' }
    }
    $resource = "releases/$($release.id)"
    foreach ($name in ($hashes.Keys | Sort-Object)) {
        if ($name -cin $release.assets.name) { continue }
        $fileName = [uri]::EscapeDataString($name)
        $null = & $Api POST "$resource/assets?name=$fileName" $null (Join-Path $Assets $name)
    }
    $release = & $Api GET $resource
    Assert-ReleaseIdentity $release
    Assert-ReleaseAssets $release -Complete
    if (!$release.draft -or !(Test-TagTarget)) { throw "Release or tag changed during upload for $tag." }

    # A delayed run for an older commit must not take Latest from a newer version.
    $latest = & $Api GET 'releases/latest'
    $promote = !$latest -or ($latest.tag_name -cmatch '^v(\d+\.\d+\.\d+)$' -and
        [version]$Version -gt [version]$Matches[1])
    $published = & $Api PATCH $resource @{ draft = $false; make_latest = $promote.ToString().ToLowerInvariant() }
    Assert-ReleaseIdentity $published
    Assert-ReleaseAssets $published -Complete
    if ($published.draft -or !$published.published_at) { throw "Could not confirm publication of $tag." }
    Write-Output "Published $($published.html_url)"
}
