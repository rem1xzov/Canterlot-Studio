#Requires -Version 7.4
param([Parameter(Mandatory)][string]$Package,[Parameter(Mandatory)][string]$ArtifactDir,[Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)
$ErrorActionPreference='Stop'; $PSNativeCommandUseErrorActionPreference=$true
if(!$IsWindows){throw 'Compile setup on Windows.'}
$package=(Resolve-Path -LiteralPath $Package).Path; $artifactDir=(Resolve-Path -LiteralPath $ArtifactDir).Path
if((Get-Content -Raw -LiteralPath "$package/canterlot.install.json"|ConvertFrom-Json).version -cne $Version){throw 'Package version mismatch'}
$source=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'Launch.cs')).ProviderPath
$script=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'setup.iss')).ProviderPath
$csc=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$iscc=Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
if(!(Test-Path -LiteralPath $iscc)){throw 'Build workstation needs Inno Setup 6.7.1+.'}
$work=[IO.Directory]::CreateTempSubdirectory('canterlot-setup-')
try {
 # The inbox compiler has legacy Windows command-line parsing. A quoted response
 # file with native absolute paths avoids ambiguous forward slashes and spaces.
 $launcher=Join-Path $work.FullName 'Launch.exe'
 $response=Join-Path $work.FullName 'csc.rsp'
 @('/nologo','/target:winexe','/platform:x64','/optimize+','/debug-','/r:System.Windows.Forms.dll',
   ('/out:"'+$launcher+'"'),('"'+$source+'"')) | Set-Content -LiteralPath $response -Encoding utf8BOM
 Write-Output "Compiling setup launcher from: $source"
 & $csc ('@'+$response)
 if(!(Test-Path -LiteralPath $launcher -PathType Leaf)){throw 'Launcher compiler did not create its expected output.'}
 & $iscc "/DProductVersion=$Version" "/DPackageDir=$package" "/DArtifactDir=$artifactDir" "/DLauncherDir=$($work.FullName)" $script
 $exe=Join-Path $artifactDir "Canterlot-Studio-$Version-Setup-win-x64.exe"
 $digest=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
 "$digest  $([IO.Path]::GetFileName($exe))"|Set-Content -LiteralPath "$exe.sha256" -Encoding ascii
}finally{ $work.Delete($true) }
