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
# Legacy Win32 message-box buttons may advertise no InvokePattern through UIA. Use the
# same real control by native HWND, verifying the dialog, control ID, and owner PID first.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class CanterlotConsentWindow {
 [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr dialog, int id);
 [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr control);
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr handle, out uint pid);
 [DllImport("user32.dll", SetLastError=true)] [return: MarshalAs(UnmanagedType.Bool)]
 public static extern bool PostMessage(IntPtr handle, uint msg, IntPtr wparam, IntPtr lparam);
}
'@
$dialogHwnd=[IntPtr]::new($window.Current.NativeWindowHandle)
$buttonHwnd=[CanterlotConsentWindow]::GetDlgItem($dialogHwnd,[int]$id)
[uint32]$ownerPid=0
[uint32]$dialogOwner=0
[void][CanterlotConsentWindow]::GetWindowThreadProcessId($dialogHwnd,[ref]$dialogOwner)
[void][CanterlotConsentWindow]::GetWindowThreadProcessId($buttonHwnd,[ref]$ownerPid)
if($buttonHwnd -eq [IntPtr]::Zero -or $dialogOwner -ne $window.Current.ProcessId -or $ownerPid -ne $dialogOwner -or [CanterlotConsentWindow]::GetDlgCtrlID($buttonHwnd) -ne [int]$id -or $button.Current.Name -cne $(if($Choice -eq 'accept'){'Yes'}else{'No'})){throw 'Consent button does not belong to the verified launcher.'}
# WM_COMMAND with BN_CLICKED (high word zero), verified ID and real button HWND is the same
# notification a legacy button sends on a click. It does not depend on dialog focus.
# Post asynchronously: accepting may enter the downloader while the test waits.
if(![CanterlotConsentWindow]::PostMessage($dialogHwnd,0x0111,[IntPtr]::new([int]$id),$buttonHwnd)){throw 'Clicking the runtime consent button failed.'}

"Clicked runtime consent: $Choice"
