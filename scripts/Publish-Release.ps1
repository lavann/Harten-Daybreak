#requires -Version 7.3
# The only workflow step with a write token. Never run the downloaded EXE here.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Bundle,
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [ValidatePattern('^[0-9a-f]{40}$')] [string] $BaseRevision
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:GITHUB_EVENT_NAME -ne 'push' -or
    $env:GITHUB_REF -cne 'refs/heads/main' -or !$env:GH_TOKEN -or
    $env:GITHUB_REPOSITORY -notmatch '^[\w.-]+/[\w.-]+$' -or $env:GITHUB_SHA -notmatch '^[a-f0-9]{40}$') {
    throw 'Publication is restricted to main-branch push jobs.'
}
$event = Get-Content -Raw -LiteralPath $env:GITHUB_EVENT_PATH | ConvertFrom-Json
if ($event.created -or $event.forced -or $event.deleted -or $event.before -cne $BaseRevision -or
    $event.after -cne $env:GITHUB_SHA -or $event.ref -cne $env:GITHUB_REF -or
    (git rev-parse HEAD) -cne $env:GITHUB_SHA) { throw 'Unexpected push or checkout.' }

$expected = Join-Path $env:RUNNER_TEMP ("release-" + [guid]::NewGuid().ToString('N') + '.md')
$plan = & "$PSScriptRoot/Test-Changelog.ps1" -BaseRevision $BaseRevision -ReleaseTag "v$Version" -NotesPath $expected -PassThru
if (!$plan.Bumped -or $plan.Version -cne $Version) { throw 'Expected a version increase on main.' }
$notes = [IO.File]::ReadAllText($expected)
if ($notes -cne [IO.File]::ReadAllText((Join-Path $Bundle 'notes.md'))) { throw 'Changelog and release notes differ.' }
$files = Join-Path $Bundle 'assets'
& "$PSScriptRoot/Test-ReleaseAssets.ps1" -Version $Version -Commit $env:GITHUB_SHA -AssetDirectory $files

$transport = {
    param($Method, $Route, $Payload, $File)
    $server = if ($File) { 'uploads.github.com' } else { 'api.github.com' }
    $request = @{
        Uri = "https://$server/repos/$env:GITHUB_REPOSITORY/$Route"
        Method = $Method
        Headers = @{ Authorization = "Bearer $env:GH_TOKEN"; Accept = 'application/vnd.github+json' }
        TimeoutSec = 90
        MaximumRedirection = 0
    }
    if ($File) {
        $request.InFile = $File
        $request.ContentType = 'application/octet-stream'
    } elseif ($Payload) {
        $request.Body = [Text.Encoding]::UTF8.GetBytes(($Payload | ConvertTo-Json -Depth 8 -Compress))
        $request.ContentType = 'application/json'
    }
    $response = Invoke-RestMethod @request -SkipHttpErrorCheck -StatusCodeVariable statusCode
    if ($statusCode -eq 404 -and $Method -eq 'GET' -and
        ($Route -eq 'releases/latest' -or $Route.StartsWith('git/ref/tags/'))) { return }
    if ($statusCode -lt 200 -or $statusCode -ge 300) { throw "GitHub returned HTTP $statusCode for $Method $Route." }
    return $response
}
. "$PSScriptRoot/Release-GitHub.ps1"
Publish-DaybreakVersion -Version $Version -Commit $env:GITHUB_SHA -Notes $notes.Trim() -Assets $files -Api $transport
