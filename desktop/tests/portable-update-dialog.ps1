param([Parameter(Mandatory)][int]$OwnerPid,[Parameter(Mandatory)][string]$ExpectedPath,[ValidateSet('accept','cancel')][string]$Choice='accept')
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:CANTERLOT_DISPOSABLE_USER -ne '1'){throw 'Disposable CI only.'}
$p=Get-Process -Id $OwnerPid
$cache=Join-Path $env:LOCALAPPDATA 'Canterlot Studio\Portable'
if($p.ProcessName -ne 'Canterlot.Studio' -or !$p.Path.StartsWith("$cache\",[StringComparison]::OrdinalIgnoreCase)){throw 'Unexpected application PID'}
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class CanterlotUpdateDialog {
 [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr hwnd,int id);
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
 [DllImport("user32.dll",SetLastError=true)] [return: MarshalAs(UnmanagedType.Bool)]
 public static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr wparam,IntPtr lparam);
}
'@
$filter=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$OwnerPid)
$deadline=[DateTime]::UtcNow.AddSeconds(35)
$window=$null
do {
    $window=[System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,$filter)|
      Where-Object {$_.Current.Name -eq 'Canterlot Studio — Обновление'}|Select-Object -First 1
    if(!$window){Start-Sleep -Milliseconds 200}
}while(!$window -and [DateTime]::UtcNow -lt $deadline)
if(!$window){throw 'Expected real native launcher confirmation did not open.'}
$desc=@($window.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object {$_.Current.Name})
if(($desc -join "`n").IndexOf($ExpectedPath,[StringComparison]::OrdinalIgnoreCase) -lt 0){throw "Wrong path in native updater confirmation: $($desc -join ' | ')"}
$id=if($Choice -eq 'accept'){6}else{2}
$hwnd=[IntPtr]::new($window.Current.NativeWindowHandle)
$button=[CanterlotUpdateDialog]::GetDlgItem($hwnd,$id)
[uint32]$owner=0
[uint32]$buttonOwner=0
[void][CanterlotUpdateDialog]::GetWindowThreadProcessId($hwnd,[ref]$owner)
[void][CanterlotUpdateDialog]::GetWindowThreadProcessId($button,[ref]$buttonOwner)
if($button -eq [IntPtr]::Zero -or $owner -ne $OwnerPid -or $buttonOwner -ne $OwnerPid){throw 'Unexpected dialog/control ownership'}
if(![CanterlotUpdateDialog]::PostMessage($hwnd,0x0111,[IntPtr]::new([int]$id),$button)){throw 'Could not click verified native dialog button'}
"Clicked native updater $Choice for PID $OwnerPid"
