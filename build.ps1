#Requires -Version 7.4
[CmdletBinding()]
param(
    [string]$Upstream = (Join-Path (Split-Path $PSScriptRoot) 'ConexyAI-pinned'),
    [switch]$Fetch,
    [ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')][string]$Version = '0.2.0',
    [string]$Output = (Join-Path $PSScriptRoot 'artifacts/private')
)
$ErrorActionPreference='Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_NOLOGO='1'
function Invoke-BuildDotNet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed ($LASTEXITCODE)" }
}
$up=[IO.Path]::GetFullPath($Upstream)
$projection=Join-Path $PSScriptRoot 'core/.upstream'
$tool=Join-Path $PSScriptRoot 'core/Projection/Projection.csproj'
if ($Fetch) {Invoke-BuildDotNet @('run','--project',$tool,'--','fetch',$up)}
if (!(Test-Path -LiteralPath $projection)) {Invoke-BuildDotNet @('run','--project',$tool,'--','prepare',$up,$projection)}
Invoke-BuildDotNet @('run','--project',$tool,'--','verify',$up,$projection)
$outputRoot=[IO.Path]::GetFullPath($Output)
if(Test-Path -LiteralPath $outputRoot) { throw 'Output already exists. Choose a new -Output folder; existing builds are never overwritten.' }
[IO.Directory]::CreateDirectory($outputRoot) | Out-Null
$stage=Join-Path $outputRoot 'package'
$core=Join-Path $stage 'core-host'
$work=[IO.Directory]::CreateTempSubdirectory('canterlot-publish-')
try {
    $ui=Join-Path $PSScriptRoot 'native/Canterlot.Studio/Canterlot.Studio.csproj'
    $helper=Join-Path $PSScriptRoot 'native/Canterlot.UpdateHelper/Canterlot.UpdateHelper.csproj'
    $hostProject=Join-Path $PSScriptRoot 'core/Host/Harmony.ConexyHost.csproj'
    $opts=@('-c','Release','-r','win-x64','--self-contained','true',"-p:Version=$Version",'-p:DebugType=none','-p:DebugSymbols=false','-p:UseSharedCompilation=false','-p:EnableWindowsTargeting=true','-m:1',"-p:PathMap=$PSScriptRoot=/src")
    Invoke-BuildDotNet (@('publish',$ui)+$opts+@('-o',$stage))
    Invoke-BuildDotNet (@('publish',$helper)+$opts+@('-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true','-o',(Join-Path $work.FullName 'helper')))
    Copy-Item -LiteralPath (Join-Path $work.FullName 'helper/Canterlot.UpdateHelper.exe') -Destination $stage
    $hostOut=Join-Path $work.FullName 'host'
    Invoke-BuildDotNet (@('publish',$hostProject)+$opts+@('-p:PlaywrightPlatform=none','-o',$hostOut))
    # No upstream server config, scripts, browser runtime, Whisper tooling, or PDB paths in the portable distribution.
    [IO.Directory]::CreateDirectory($core) | Out-Null
    Get-ChildItem -LiteralPath $hostOut -Filter '*.dll' -File | Copy-Item -Destination $core
    foreach($name in 'Harmony.ConexyHost.exe','Harmony.ConexyHost.runtimeconfig.json','Harmony.ConexyHost.deps.json'){
        Copy-Item -LiteralPath (Join-Path $hostOut $name) -Destination $core
    }
    foreach($name in 'Canterlot.Studio.exe','Canterlot.UpdateHelper.exe','core-host/ConexyAI.dll','core-host/coreclr.dll','coreclr.dll'){
        if(!(Test-Path -LiteralPath (Join-Path $stage $name) -PathType Leaf)){throw "Not a complete self-contained layout: $name"}
    }
    foreach($doc in 'LICENSE','THIRD_PARTY.md'){ Copy-Item -LiteralPath (Join-Path $PSScriptRoot $doc) -Destination $stage }
    # Generate a reviewable package inventory from the actual merged dependency manifests.
    $inventory=Get-ChildItem -LiteralPath $stage -Recurse -Filter '*.deps.json' -File | ForEach-Object {
        $manifest=Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json -AsHashtable
        foreach($lib in $manifest.libraries.Keys){if($manifest.libraries[$lib].type -eq 'package'){ $lib }}
    }
    $inventory | Sort-Object -Unique | Set-Content -LiteralPath (Join-Path $stage 'DEPENDENCIES.txt') -Encoding utf8NoBOM
    $files=@(Get-ChildItem -LiteralPath $stage -Recurse -File | ForEach-Object {
        $rel=[IO.Path]::GetRelativePath($stage,$_.FullName).Replace('\','/')
        if($rel -match '(^|/)(\.git($|/)|\.env($|\.)|appsettings[^/]*\.json$|(?:python|pyside|shiboken)[^/]*\.(?:dll|exe|pyd|zip)$)|\.(?:cs|csproj|py|pyd|pdb|pem|pfx|key)$'){throw "Unexpected private or development file: $rel"}
        $rel
    } | Sort-Object -CaseSensitive)
    @{product='CanterlotStudio';version=$Version;files=$files} | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $stage 'canterlot.install.json') -Encoding utf8NoBOM
    $zip=Join-Path $outputRoot "Canterlot-Studio-$Version-win-x64.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($stage,$zip,[IO.Compression.CompressionLevel]::Optimal,$false)
    $digest=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    "$digest  $([IO.Path]::GetFileName($zip))" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
    Write-Output "Private candidate only: $zip ($digest). No upload or publication."
} finally { if ($work.Exists) {$work.Delete($true)} }
