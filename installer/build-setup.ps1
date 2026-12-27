#Requires -Version 7.4
param([Parameter(Mandatory)][string]$Package,[Parameter(Mandatory)][string]$ArtifactDir,[Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)
$ErrorActionPreference='Stop'; $PSNativeCommandUseErrorActionPreference=$true
if(!$IsWindows){throw 'Compile setup on Windows.'}
$package=(Resolve-Path -LiteralPath $Package).Path; $artifactDir=(Resolve-Path -LiteralPath $ArtifactDir).Path
if((Get-Content -Raw -LiteralPath "$package/canterlot.install.json"|ConvertFrom-Json).version -cne $Version){throw 'Package version mismatch'}
$csc=Join-Path $env:SystemRoot 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$iscc=Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe'
if(!(Test-Path -LiteralPath $iscc)){throw 'Build workstation needs Inno Setup 6.7.1+.'}
$work=[IO.Directory]::CreateTempSubdirectory('canterlot-setup-')
try {
 & $csc /nologo /target:winexe /platform:x64 /optimize+ /debug- /r:System.Windows.Forms.dll "/out:$($work.FullName)/Launch.exe" "$PSScriptRoot/Launch.cs"
 & $iscc "/DProductVersion=$Version" "/DPackageDir=$package" "/DArtifactDir=$artifactDir" "/DLauncherDir=$($work.FullName)" "$PSScriptRoot/setup.iss"
 $exe=Join-Path $artifactDir "Canterlot-Studio-$Version-Setup-win-x64.exe"
 $digest=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
 "$digest  $([IO.Path]::GetFileName($exe))"|Set-Content -LiteralPath "$exe.sha256" -Encoding ascii
}finally{ $work.Delete($true) }
