#requires -Version 7.3
# An external accessibility client for the preview only, on a fresh hosted VM.
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $Executable)
$ErrorActionPreference='Stop'
if (!$IsWindows -or $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:RUNNER_OS -cne 'Windows') { throw 'A disposable GitHub-hosted Windows VM is required.' }
$package=Get-Item -LiteralPath $Executable
if ($package.Name -cnotmatch '^Harten\.Daybreak-v\d+\.\d+\.\d+-win-x64\.exe$' -or
    $package.VersionInfo.ProductVersion -cne ($package.Name.Split('-')[1].Substring(1)+'+'+$env:GITHUB_SHA)) {
    throw 'Unexpected package identity.'
}
Add-Type -AssemblyName UIAutomationTypes,UIAutomationClient
$element=[System.Windows.Automation.AutomationElement]
$root=$element::RootElement
$kids=[System.Windows.Automation.TreeScope]::Children
$desc=[System.Windows.Automation.TreeScope]::Descendants
$hash=(Get-FileHash -LiteralPath $package.FullName).Hash
$sample=Start-Process -FilePath $package.FullName -ArgumentList '--shell-preview','Harten' -WindowStyle Hidden -PassThru
$owned=[System.Windows.Automation.PropertyCondition]::new($element::ProcessIdProperty,$sample.Id)
function Find-PreviewElement([string] $id) {
    $byId=[System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty,$id)
    for($attempt=0;$attempt -lt 55;$attempt++) {
        if($sample.HasExited){throw 'The preview ended too soon.'}
        foreach($top in $root.FindAll($kids,$owned)){
            try {
                $match=$top.FindFirst($desc,$byId)
                if($match -and $match.Current.IsEnabled -and !$match.Current.IsOffscreen){return $match}
            } catch [System.Windows.Automation.ElementNotAvailableException] { }
        }
        Start-Sleep -Milliseconds 120
    }
    throw "Missing accessible shell control $id."
}
function Invoke-PreviewButton($button){
    if ($button.Current.ProcessId -ne $sample.Id -or !$button.Current.Name -or !$button.Current.IsKeyboardFocusable) {
        throw 'The preview button is not a named keyboard target.'
    }
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
try {
    $exitButton=Find-PreviewElement 'ReturnButton'
    Invoke-PreviewButton (Find-PreviewElement 'StartButton')
    $query=Find-PreviewElement 'ShellQuery'
    if (!$query.Current.IsKeyboardFocusable -or !$query.Current.Name){throw 'Search needs an accessible name and focus.'}
    $query.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('Calculator')
    Start-Sleep -Milliseconds 280
    Invoke-PreviewButton (Find-PreviewElement 'StartCalc')
    $opened=$false
    for ($i=0;$i -lt 45 -and !$opened;$i++) {
        Start-Sleep -Milliseconds 120
        $opened=@($root.FindAll($kids,$owned) | Where-Object { $_.Current.Name -eq 'Calculator' }).Count -gt 0
        if (!$opened) {
            $byTitle=[System.Windows.Automation.PropertyCondition]::new($element::NameProperty,'Calculator')
            foreach ($frame in $root.FindAll($kids,$owned)) {
                $opened=@($frame.FindAll($desc,$byTitle) | Where-Object { $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Window }).Count -gt 0
                if ($opened) {break}
            }
        }
    }
    if (!$opened){throw 'Calculator was not reachable from the filtered Start menu.'}
    Invoke-PreviewButton $exitButton
    if (!$sample.WaitForExit(7000) -or $sample.ExitCode -ne 0){throw 'The preview did not exit cleanly.'}
    if ((Get-FileHash -LiteralPath $package.FullName).Hash -ne $hash) { throw 'Package changed.' }
    Write-Output "PASS external UI Automation · keyboard targets, search, calculator, return · SHA256 $hash"
}
finally {
    if (!$sample.HasExited) { $null=$sample.CloseMainWindow() }
    $sample.Dispose()
}
