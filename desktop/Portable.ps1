param([string]$Core="$PSScriptRoot/../artifacts/private/package/core-host",
 [string]$Out="$PSScriptRoot/../artifacts/Canterlot-Studio.exe")
$Out=[IO.Path]::GetFullPath($Out)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
New-Item -ItemType Directory -Force -Path (Split-Path $Out) | Out-Null
$stage=[IO.Directory]::CreateTempSubdirectory("CanterlotBuild").FullName
if(!(Test-Path "$Core/Harmony.ConexyHost.exe")){throw "Pass -Core pointing at a built Canterlot core-host"}
node build.cjs
if($LASTEXITCODE){throw 'React build failed'}
dotnet publish Canterlot.csproj -c Release -o $stage --self-contained false --nologo -v:q
if($LASTEXITCODE){throw 'Desktop build failed'}
Copy-Item $Core "$stage/core-host" -Recurse
Copy-Item ../LICENSE,../THIRD_PARTY.md $stage
Copy-Item ../notices "$stage/notices" -Recurse
$runtime=Join-Path $stage runtime
New-Item $runtime -ItemType Directory | Out-Null
$dotnet=Split-Path (Get-Command dotnet.exe).Source
Copy-Item "$dotnet/dotnet.exe","$dotnet/LICENSE.txt","$dotnet/ThirdPartyNotices.txt" $runtime
foreach($part in 'host/fxr','shared/Microsoft.NETCore.App','shared/Microsoft.AspNetCore.App','shared/Microsoft.WindowsDesktop.App'){
 $v=Get-ChildItem "$dotnet/$part" -Directory | Where-Object Name -like '10.0.*' | Sort-Object {[version]$_.Name} -Descending | Select-Object -First 1
 New-Item "$runtime/$part" -ItemType Directory -Force | Out-Null
 Copy-Item $v.FullName "$runtime/$part" -Recurse
}
$zip=$stage+'.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($stage,$zip,[IO.Compression.CompressionLevel]::Fastest,$false)
& "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /target:winexe /platform:x64 /optimize /win32icon:assets\studio.ico "/resource:$zip,payload" /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll "/out:$Out" pack\Launch.cs
if($LASTEXITCODE){throw 'Portable build failed'}
Get-Item $Out | Select-Object FullName,Length
if((Split-Path $stage) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and (Split-Path $stage -Leaf) -like 'CanterlotBuild*'){
 Remove-Item -LiteralPath $stage -Recurse -Force
 Remove-Item -LiteralPath $zip
}
