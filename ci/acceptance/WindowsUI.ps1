#Requires -Version 5.1
# Run with Windows PowerShell -STA, on a fresh isolated runner profile.
param([Parameter(Mandatory)][string]$Package,[Parameter(Mandatory)][string]$ProviderDll,[string]$InstalledShortcut,[string]$ExpectedRuntime)
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -and $env:CANTERLOT_DISPOSABLE_USER -ne '1'){throw 'Only run under an isolated disposable Windows user, never a real application profile.'}
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$dir=Join-Path ([IO.Path]::GetTempPath()) ('canterlot-uia-'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($dir) | Out-Null
$endpointFile=Join-Path $dir 'fixture.url'
$workspace=Join-Path $dir 'project'
[IO.Directory]::CreateDirectory($workspace) | Out-Null
[IO.File]::WriteAllText((Join-Path $workspace 'sample.txt'),'canterlot-fixture-contents')
function Wait-For($predicate,$description,[int]$seconds=40){
    $until=[DateTime]::UtcNow.AddSeconds($seconds)
    do {try{$v=&$predicate;if($null -ne $v -and $v -ne $false){return $v}}catch [System.Windows.Automation.ElementNotAvailableException]{}
        Start-Sleep -Milliseconds 200}while([DateTime]::UtcNow -lt $until)
    throw "Timeout waiting for $description"
}
function ById($scope,[string]$id){$scope.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
    [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id))}
function Click($el){$el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()}
function SetText($el,$value){$el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value)}
function FindGlobalId([int]$pidFilter,[string]$id){
    $conds=[System.Windows.Automation.Condition[]]@(
       [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$pidFilter),
       [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id))
    [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.AndCondition]::new($conds))
}
function UIContains($el,[string]$needle){
    $all=$el.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition)
    foreach($child in $all){if($child.Current.Name -like "*$needle*"){return $true}
        $v=$null;if($child.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern,[ref]$v) -and $v.Current.Value -like "*$needle*"){return $true}
        $t=$null;if($child.TryGetCurrentPattern([System.Windows.Automation.TextPattern]::Pattern,[ref]$t) -and $t.DocumentRange.GetText(22000) -like "*$needle*"){return $true}}
    return $false
}
$server=$null;$studio=$null
try{
    $server=Start-Process -FilePath 'dotnet' -ArgumentList @("`"$ProviderDll`"",'serve',"`"$endpointFile`"") -PassThru
    [void](Wait-For {if(Test-Path -LiteralPath $endpointFile){([IO.File]::ReadAllText($endpointFile) -match '^http://127\.0\.0\.1:[0-9]+/v1$')}} 'loopback fixture')
    if ($InstalledShortcut) {
        $studioExe=Join-Path $Package 'Canterlot.Studio.exe'
        Start-Process -FilePath $InstalledShortcut -ArgumentList @('--workspace',"`"$workspace`"")
        $studio=Wait-For {Get-Process -Name 'Canterlot.Studio' -ErrorAction SilentlyContinue|Where-Object {$_.Path -eq $studioExe}|Select-Object -First 1} 'installed shortcut started WPF'
    } else {$studio=Start-Process -FilePath (Join-Path $Package 'Canterlot.Studio.exe') -ArgumentList @('--workspace',"`"$workspace`"") -PassThru}
    $window=Wait-For {FindGlobalId $studio.Id 'StudioWindow'} 'real WPF main window'
    if ($ExpectedRuntime) {
        $clr=@($studio.Modules|Where-Object ModuleName -eq 'coreclr.dll'|ForEach-Object FileName)
        $prefix=[IO.Path]::GetFullPath($ExpectedRuntime).TrimEnd('\')+'\'
        if($clr.Count -ne 1 -or !$clr[0].StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)){throw 'Installed launcher did not actually load private CoreCLR.'}
    }
    foreach($id in 'Composer','Send','ProfilePicker','CheckUpdates'){[void](Wait-For {ById $window $id} "control $id")}
    Click (ById $window 'ProviderSettings')
    $endpoint=Wait-For {FindGlobalId $studio.Id 'Endpoint'} 'connection form'
    SetText $endpoint ([IO.File]::ReadAllText($endpointFile))
    SetText (FindGlobalId $studio.Id 'Model') 'canterlot-fixture'
    Click (FindGlobalId $studio.Id 'SaveProvider')
    [void](Wait-For {if(!(FindGlobalId $studio.Id 'SettingsDialog')){$b=ById $window 'Send';if($b -and $b.Current.IsEnabled){$b}}} 'settings saved and Send enabled')
    SetText (ById $window 'Composer') 'Read sample.txt and confirm.'
    Click (ById $window 'Send')
    [void](Wait-For {UIContains $window 'CANTERLOT_LOOPBACK_OK'} 'actual response in native window' 80)
    if([IO.File]::ReadAllText((Join-Path $workspace 'sample.txt')) -ne 'canterlot-fixture-contents'){throw 'Read-only case modified the fixture.'}
    'Passed: launched packaged WPF EXE, configured loopback, clicked Send, observed response after actual project read. No cloud model.'
}finally{
    foreach($p in @($studio,$server)){if($p -and !$p.HasExited){$p.Kill();$p.WaitForExit(5000)|Out-Null}}
    if([IO.Directory]::Exists($dir)){[IO.Directory]::Delete($dir,$true)}
}
