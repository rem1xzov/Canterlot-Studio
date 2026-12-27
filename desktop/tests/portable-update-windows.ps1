# Run AFTER portable-windows.cjs (its isolated profile already has the hash-verified runtime).
param([Parameter(Mandatory)][string]$Product)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
if($env:GITHUB_ACTIONS -ne 'true' -or $env:CANTERLOT_DISPOSABLE_USER -ne '1'){throw 'Only disposable Windows CI is supported.'}
$real=(Resolve-Path -LiteralPath $Product).Path
$version=[Reflection.AssemblyName]::GetAssemblyName($real).Version
if($version.Build -le 0){throw 'Use a prior stable fixture version'}
$old=('{0}.{1}.{2}.0' -f $version.Major,$version.Minor,($version.Build-1))
$tmp=[IO.Directory]::CreateTempSubdirectory('CanterlotPortableFixture').FullName
# Force a genuinely new MVID cache expansion (the EXE is byte-identical to the
# already-tested candidate). The public launcher must reuse its validated runtime
# pins without a second consent dialog or download. Preserve the exact old cache.
$cache=Join-Path $env:LOCALAPPDATA 'Canterlot Studio/Portable'
$archives=Join-Path $env:LOCALAPPDATA 'Canterlot Studio/RuntimeArchives'
if(!(Test-Path -LiteralPath $cache) -or @(Get-ChildItem -LiteralPath $archives -Filter '*.zip').Count -lt 2){throw 'Run the real portable acceptance test first.'}
# Prior smoke leaves its disposable editors running; stop only apps belonging to this exact private cache.
@(Get-Process -Name 'Canterlot.Studio' -ErrorAction SilentlyContinue) | Where-Object { $_.Path -and $_.Path.StartsWith($cache+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) } | Stop-Process -Force
$end=[DateTime]::UtcNow.AddSeconds(15)
do {try{Move-Item -LiteralPath $cache -Destination (Join-Path $tmp 'previous-cache') -ErrorAction Stop;break}catch{if([DateTime]::UtcNow -gt $end){throw};Start-Sleep -Milliseconds 200}}while($true)
try{
 foreach($what in 'old','failed'){
  $v=if($what -eq 'old'){$old}else{$version.ToString()}
  $src=@"
using System;
using System.Reflection;
using System.Threading;
[assembly:AssemblyTitle("Canterlot Studio")]
[assembly:AssemblyProduct("Canterlot Studio")]
[assembly:AssemblyVersion("$v")]
class Fixture { static void Main(){
 var id=Environment.GetEnvironmentVariable("CANTERLOT_PORTABLE_FAILED");
 if(id!=null)using(var h=EventWaitHandle.OpenExisting(@"Local\Canterlot-"+id))h.Set();
}}
"@
  Set-Content -LiteralPath "$tmp/$what.cs" -Value $src -Encoding utf8NoBOM
  & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /target:winexe /platform:x64 /optimize "/out:$tmp/$what.exe" "$tmp/$what.cs"
 }
 dotnet run --project "$PSScriptRoot/../../native/Canterlot.Update.Tests" -c Release
 dotnet run --project "$PSScriptRoot/../../native/Canterlot.Update.Tests" -c Release -- "$tmp/old.exe" $real "$tmp/failed.exe"
} finally {
 @(Get-Process -Name 'Canterlot.Studio' -ErrorAction SilentlyContinue) | Where-Object { $_.Path -and $_.Path.StartsWith($cache+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) } | Stop-Process -Force
 Remove-Item -LiteralPath $tmp -Recurse -Force
}
