param([Parameter(Mandatory)][int]$OwnerPid,[Parameter(Mandatory)][string]$ExpectedPath,[ValidateSet('accept','cancel')][string]$Choice='accept')
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:CANTERLOT_DISPOSABLE_USER -ne '1'){throw 'Disposable CI only.'}
$p=Get-Process -Id $OwnerPid
$cache=Join-Path $env:LOCALAPPDATA 'Canterlot Studio\Portable'
if($p.ProcessName -ne 'Canterlot.Studio' -or !$p.Path.StartsWith("$cache\",[StringComparison]::OrdinalIgnoreCase)){throw 'Unexpected application PID'}
# WinForms native MessageBoxes can be owned by the editor and hidden from UIA RootElement
# children. Enumerate Win32 windows by process ID and validate the exact dialog and path.
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class CanterlotUpdateDialog {
 delegate bool EnumProc(IntPtr w,IntPtr data);
 [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb,IntPtr data);
 [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr w,EnumProc cb,IntPtr data);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr w,StringBuilder text,int cap);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr w,StringBuilder text,int cap);
 [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
 [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr SendMessageTimeout(IntPtr w,uint msg,UIntPtr cap,StringBuilder text,uint flags,uint timeout,out UIntPtr result);
 [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr hwnd,int id);
 [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr hwnd);
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
 [DllImport("user32.dll",SetLastError=true)] [return: MarshalAs(UnmanagedType.Bool)]
 public static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr wparam,IntPtr lparam);
 public static string Caption(IntPtr w) {var text=new StringBuilder(32768);GetWindowText(w,text,text.Capacity);return text.ToString();}
 // GetWindowText from another process retrieves window captions but not arbitrary control text.
 static string ControlText(IntPtr w){var text=new StringBuilder(32768);UIntPtr result;
  var ok=SendMessageTimeout(w,0x000D,(UIntPtr)(uint)text.Capacity,text,0x0002,1000,out result); // WM_GETTEXT, SMTO_ABORTIFHUNG
  return ok!=IntPtr.Zero?text.ToString():Caption(w);
 }
 public static string ClassName(IntPtr w) {var text=new StringBuilder(256);GetClassName(w,text,text.Capacity);return text.ToString();}
 public static IntPtr[] Windows(uint pid) {
  var found=new List<IntPtr>();EnumWindows((w,data)=>{uint p;GetWindowThreadProcessId(w,out p);if(p==pid && IsWindowVisible(w))found.Add(w);return true;},IntPtr.Zero);return found.ToArray();
 }
 public static string[] ChildText(IntPtr hwnd,uint pid) {
  var lines=new List<string>();EnumChildWindows(hwnd,(w,data)=>{uint p;GetWindowThreadProcessId(w,out p);if(p==pid) {string t=ControlText(w);if(t.Length>0)lines.Add(t);}return true;},IntPtr.Zero);return lines.ToArray();
 }
}
'@
$title='Canterlot Studio — Обновление'
$deadline=[DateTime]::UtcNow.AddSeconds(35)
$matches=@()
do {
    $matches=@([CanterlotUpdateDialog]::Windows($OwnerPid) | Where-Object {
        [CanterlotUpdateDialog]::ClassName($_) -eq '#32770' -and [CanterlotUpdateDialog]::Caption($_) -ceq $title
    })
    if($matches.Count -eq 0){Start-Sleep -Milliseconds 200}
}while($matches.Count -eq 0 -and [DateTime]::UtcNow -lt $deadline)
if($matches.Count -ne 1){
    foreach($w in [CanterlotUpdateDialog]::Windows($OwnerPid)){
        Write-Output "Window $w ([CanterlotUpdateDialog] class: $([CanterlotUpdateDialog]::ClassName($w))): $([CanterlotUpdateDialog]::Caption($w))"
        if([CanterlotUpdateDialog]::ClassName($w) -eq '#32770'){
            Write-Output ([CanterlotUpdateDialog]::ChildText($w,$OwnerPid) -join "`n")
        }
    }
    throw "Expected one real native launcher confirmation; found $($matches.Count)."
}
$hwnd=$matches[0]
$desc=@([CanterlotUpdateDialog]::ChildText($hwnd,$OwnerPid))
if(($desc -join "`n").IndexOf($ExpectedPath,[StringComparison]::OrdinalIgnoreCase) -lt 0){throw "Wrong path in native updater confirmation: $($desc -join ' | ')"}
$id=if($Choice -eq 'accept'){6}else{2}
$button=[CanterlotUpdateDialog]::GetDlgItem($hwnd,$id)
[uint32]$owner=0
[uint32]$buttonOwner=0
[void][CanterlotUpdateDialog]::GetWindowThreadProcessId($hwnd,[ref]$owner)
[void][CanterlotUpdateDialog]::GetWindowThreadProcessId($button,[ref]$buttonOwner)
if($button -eq [IntPtr]::Zero -or $owner -ne $OwnerPid -or $buttonOwner -ne $OwnerPid -or [CanterlotUpdateDialog]::GetDlgCtrlID($button) -ne $id){throw 'Unexpected dialog/control ownership'}
if(![CanterlotUpdateDialog]::PostMessage($hwnd,0x0111,[IntPtr]::new([int]$id),$button)){throw 'Could not click verified native dialog button'}
"Clicked native updater $Choice for PID $OwnerPid"
exit 0
