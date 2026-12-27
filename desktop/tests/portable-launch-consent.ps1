#Requires -Version 5.1
# Only the disposable Windows CI profile. Never use a real user's local runtime/cache.
param([Parameter(Mandatory)][string]$Product,[ValidateSet('decline','accept','diagnose')][string]$Choice='accept')
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:CANTERLOT_DISPOSABLE_USER -ne '1'){throw 'Disposable CI profile is required.'}
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$exe=(Resolve-Path -LiteralPath $Product).Path
$exeFolder=Split-Path $exe
if($Choice -eq 'diagnose') {
 $launchers=@(Get-Process -Name 'Canterlot-Studio','Canterlot.Studio' -ErrorAction SilentlyContinue)
 foreach($p in $launchers) {
  Write-Output "PID=$($p.Id) ($($p.ProcessName))"
  $filter=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$p.Id)
  foreach($window in [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,$filter)) {
   Write-Output "Window: $($window.Current.Name)"
   foreach($c in $window.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition) | Select-Object -First 12) { if($c.Current.Name){Write-Output "  $($c.Current.AutomationId): $($c.Current.Name)"} }
  }
 }
 return
}
$deadline=[DateTime]::UtcNow.AddSeconds(35)
$window=$null
# The Node smoke owns the launcher process. Wait for the consent from that exact executable.
do {
 $launchers=@(Get-Process -Name 'Canterlot-Studio' -ErrorAction SilentlyContinue|Where-Object {$_.Path -eq $exe})
 foreach($p in $launchers){
  $filter=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$p.Id)
  $window=[System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,$filter)|Where-Object {$_.Current.Name -eq 'Canterlot Studio - First launch'}|Select-Object -First 1
  if($window){break}
 }
 if(!$window){Start-Sleep -Milliseconds 200}
}while(!$window -and [DateTime]::UtcNow -lt $deadline)
if(!$window){throw 'First-launch Microsoft runtime consent not found.'}
# Standard Win32 MessageBox command IDs: IDYES=6, IDNO=7.
$id=if($Choice -eq 'accept'){'6'}else{'7'}
$condition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id)
$button=$window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
if(!$button){throw "Runtime consent button $id not found"}
$button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
"Clicked runtime consent: $Choice"
