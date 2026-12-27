#requires -Version 7.3
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $OutputPath)
$ErrorActionPreference = 'Stop'
$package = Get-Content -LiteralPath "$PSScriptRoot/package.json" -Raw | ConvertFrom-Json
if ($package.publisher -cne 'harten' -or $package.name -cne 'daybreak-activity' -or
    $package.version -cnotmatch '^\d+\.\d+\.\d+$' -or $package.engines.vscode -cne '^1.85.0') {
    throw 'Unexpected bridge identity or VS Code engine.'
}
$manifest = @"
<?xml version="1.0" encoding="utf-8"?>
<PackageManifest Version="2.0.0" xmlns="http://schemas.microsoft.com/developer/vsx-schema/2011">
  <Metadata>
    <Identity Language="en-US" Id="daybreak-activity" Version="$($package.version)" Publisher="harten"/>
    <DisplayName>Daybreak Activity</DisplayName>
    <Description>Show local VS Code task and debug activity in Harten Daybreak.</Description>
    <Tags>Daybreak</Tags>
    <Categories>Other</Categories>
    <GalleryFlags>Public</GalleryFlags>
    <License>extension/LICENSE.txt</License>
    <Properties>
      <Property Id="Microsoft.VisualStudio.Code.Engine" Value="^1.85.0"/>
      <Property Id="Microsoft.VisualStudio.Code.ExtensionKind" Value="ui"/>
      <Property Id="Microsoft.VisualStudio.Services.Links.Source" Value="https://github.com/lavann/Harten-Daybreak"/>
    </Properties>
  </Metadata>
  <Installation><InstallationTarget Id="Microsoft.VisualStudio.Code"/></Installation>
  <Dependencies/>
  <Assets>
    <Asset Type="Microsoft.VisualStudio.Code.Manifest" Path="extension/package.json" Addressable="true"/>
    <Asset Type="Microsoft.VisualStudio.Services.Content.Details" Path="extension/README.md" Addressable="true"/>
    <Asset Type="Microsoft.VisualStudio.Services.Content.License" Path="extension/LICENSE.txt" Addressable="true"/>
  </Assets>
</PackageManifest>
"@
$types = @'
<?xml version="1.0" encoding="utf-8"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="json" ContentType="application/json"/>
  <Default Extension="js" ContentType="application/javascript"/>
  <Default Extension="md" ContentType="text/markdown"/>
  <Default Extension="txt" ContentType="text/plain"/>
  <Default Extension="vsixmanifest" ContentType="text/xml"/>
</Types>
'@
$files = [ordered]@{
    '[Content_Types].xml' = $types
    'extension.vsixmanifest' = $manifest
    'extension/package.json' = [IO.File]::ReadAllText("$PSScriptRoot/package.json")
    'extension/extension.js' = [IO.File]::ReadAllText("$PSScriptRoot/extension.js")
    'extension/README.md' = [IO.File]::ReadAllText("$PSScriptRoot/../../docs/vs-code.md")
    'extension/LICENSE.txt' = [IO.File]::ReadAllText("$PSScriptRoot/../../LICENSE")
}
$path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
if ([IO.Path]::GetExtension($path) -ine '.vsix') { throw 'Choose a .vsix output file.' }
$zip = [IO.Compression.ZipFile]::Open($path, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($name in $files.Keys) {
        $entry = $zip.CreateEntry($name, [IO.Compression.CompressionLevel]::NoCompression)
        $entry.LastWriteTime = [DateTimeOffset]::FromUnixTimeSeconds(946684800)
        $stream = $entry.Open()
        try {
            $bytes = [Text.Encoding]::UTF8.GetBytes($files[$name].ReplaceLineEndings([string][char]10))
            $stream.Write($bytes, 0, $bytes.Length)
        } finally { $stream.Dispose() }
    }
} finally { $zip.Dispose() }
Write-Host "Packaged harten.daybreak-activity v$($package.version)"
