#Requires -Version 7.4
param([Parameter(Mandatory)][string]$Setup,[Parameter(Mandatory)][string]$TestedTree,[Parameter(Mandatory)][string]$ProviderDll)
$ErrorActionPreference='Stop'; $PSNativeCommandUseErrorActionPreference=$true
if($env:GITHUB_ACTIONS -ne 'true' -and $env:CANTERLOT_DISPOSABLE_USER -ne '1'){throw 'Only run under an isolated disposable Windows user.'}
$setup=(Resolve-Path -LiteralPath $Setup).Path; $root=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs/Canterlot Studio Desktop'
if(Test-Path -LiteralPath $root){throw 'Disposable install directory already present; will not change it.'}
$log=Join-Path $env:TEMP ('canterlot-setup-'+[guid]::NewGuid().ToString('N')+'.log')
function Install($argsList){$p=Start-Process -FilePath $setup -ArgumentList $argsList -Wait -PassThru;return $p.ExitCode}
# Runner has a global SDK: force the missing-framework path without removing shared system software.
if((Install @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/PRIVATEFRAMEWORK')) -eq 0){throw 'Unattended download without consent was not refused.'}
if(Test-Path "$root/runtime/dotnet.exe"){throw 'Runtime written without consent.'}
if((Install @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/PRIVATEFRAMEWORK','/ACQUIRE_RUNTIME',"/LOG=`"$log`"")) -ne 0){Get-Content -Tail 35 $log;throw 'Per-user setup failed.'}
$live=Join-Path $root 'app'; $private=Join-Path $root 'runtime'
foreach($p in 'dotnet.exe','host/fxr/10.0.16/hostfxr.dll','shared/Microsoft.NETCore.App/10.0.16/coreclr.dll','shared/Microsoft.WindowsDesktop.App/10.0.16/PresentationFramework.dll','shared/Microsoft.AspNetCore.App/10.0.16/Microsoft.AspNetCore.dll'){
 if(!(Test-Path -LiteralPath (Join-Path $private $p) -PathType Leaf)){throw "Missing $p"}
}
$manifest=Get-Content "$TestedTree/canterlot.install.json" -Raw|ConvertFrom-Json
foreach($p in @($manifest.files)+@('canterlot.install.json')){
 if((Get-FileHash -LiteralPath "$TestedTree/$p").Hash -ne (Get-FileHash -LiteralPath "$live/$p").Hash){throw "Installed content differs: $p"}
}
$shortcut=Join-Path ([Environment]::GetFolderPath('Programs')) 'Canterlot Studio.lnk'
if(!(Test-Path $shortcut)){throw 'Missing Start Menu shortcut.'}
$sh=(New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
if($sh.TargetPath -ne (Join-Path $root 'Launch.exe')){throw 'Wrong Start Menu target.'}
$uiTest=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'WindowsUI.ps1')).ProviderPath
$provider=(Resolve-Path -LiteralPath $ProviderDll).ProviderPath
$windowsPowerShell=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
& $windowsPowerShell -NoProfile -STA -File $uiTest -Package $live -ProviderDll $provider -InstalledShortcut $shortcut -ExpectedRuntime $private
Write-Output 'PASS Windows: Setup download consent, SHA-pinned app-private install, exact app files, installed shortcut, private CLR/WPF, core read and response.'
