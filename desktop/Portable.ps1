param([string]$Core="$PSScriptRoot/../artifacts/private/package/core-host",
 [string]$Out="$PSScriptRoot/../artifacts/Canterlot-Studio.exe")
$Out=[IO.Path]::GetFullPath($Out)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
New-Item -ItemType Directory -Force -Path (Split-Path $Out) | Out-Null
$work=[IO.Directory]::CreateTempSubdirectory("CanterlotBuild").FullName
$stage=Join-Path $work 'package'
$zip=Join-Path $work 'payload.zip'
try {
 if(!(Test-Path "$Core/Harmony.ConexyHost.exe")){throw "Pass -Core pointing at a built Canterlot core-host"}
 node build.cjs
 if($LASTEXITCODE){throw 'React build failed'}
 dotnet publish Canterlot.csproj -c Release -r win-x64 -o $stage --self-contained false --nologo -v:q -p:DebugType=none -p:DebugSymbols=false "-p:PathMap=$PSScriptRoot=/src"
 if($LASTEXITCODE){throw 'Desktop build failed'}
 Copy-Item $Core "$stage/core-host" -Recurse
 Copy-Item ../LICENSE,../THIRD_PARTY.md $stage
 Copy-Item ../notices "$stage/notices" -Recurse
 # The runtime itself is NOT repackaged. Use the same reviewed pins as the earlier installer.
 $pins=@{}
 foreach($line in Get-Content ../installer/runtime-pins.iss){if($line -match '^#define (RuntimeVersion|WebUrl|WebSha256|DesktopUrl|DesktopSha256) "([^"\r\n]+)"$'){$pins[$Matches[1]]=$Matches[2]}}
 if($pins.Count -ne 5 -or $pins.RuntimeVersion -notmatch '^10\.0\.\d+$'){throw 'Invalid official runtime pins'}
 foreach($kind in 'Web','Desktop'){
  if($pins["${kind}Sha256"] -notmatch '^[a-f0-9]{64}$' -or $pins["${kind}Url"] -notmatch '^https://builds\.dotnet\.microsoft\.com/dotnet/[-a-zA-Z0-9./]+/[-a-zA-Z0-9.]+\.zip$'){throw "Invalid runtime source: $kind"}
 }
 $generated=Join-Path $work 'RuntimePins.cs'
 $source=@("static class RuntimePins {", (' internal const string Version = "'+$pins.RuntimeVersion+'";'))
 foreach($key in 'WebUrl','WebSha256','DesktopUrl','DesktopSha256'){$source+=(' internal const string '+$key+' = "'+$pins[$key]+'";')}
 $source+='}'
 Set-Content -LiteralPath $generated -Value $source -Encoding utf8NoBOM
 foreach($file in Get-ChildItem -LiteralPath $stage -Recurse -File){
  $rel=[IO.Path]::GetRelativePath($stage,$file.FullName).Replace('\','/')
  if($rel -match '(^runtime/|(^|/)(coreclr|hostfxr|hostpolicy|vcruntime140_cor3|D3DCompiler_47_cor3|wpfgfx_cor3|PresentationNative_cor3)\.dll$|(^|/)dotnet\.exe$|\.(pdb|cs|py|key|pem|pfx)$)'){throw "Unexpected runtime or development file in portable distributable: $rel"}
 }
 [IO.Compression.ZipFile]::CreateFromDirectory($stage,$zip,[IO.Compression.CompressionLevel]::Fastest,$false)
 & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize /win32icon:assets\studio.ico "/resource:$zip,payload" /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:System.Drawing.dll "/out:$Out" pack\Launch.cs pack\LauncherRecord.cs $generated
 if($LASTEXITCODE){throw 'Portable build failed'}
 Get-Item $Out | Select-Object FullName,Length
} finally {
 if((Split-Path $work) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and (Split-Path $work -Leaf) -like 'CanterlotBuild*'){Remove-Item -LiteralPath $work -Recurse -Force}
}
