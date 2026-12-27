# The existing portable smoke/rollback tests run first to obtain official hash-verified runtime ZIPs.
# Build two private test packages with ONLY the update HTTP transport replaced.
# Neither package (nor injected source) enters the release staging directory.
param([Parameter(Mandatory)][string]$Product)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
if($env:GITHUB_ACTIONS -ne 'true' -or $env:CANTERLOT_DISPOSABLE_USER -ne '1'){throw 'Disposable Windows CI required.'}
$repo=(Resolve-Path "$PSScriptRoot/../..").Path
$real=(Resolve-Path -LiteralPath $Product).Path
$core=(Resolve-Path "$repo/artifacts/private/package/core-host").Path
$version=[Reflection.AssemblyName]::GetAssemblyName($real).Version.ToString(3)
$oldCommit='e55013aceed5a3a33a6c6f63821fbfd6b1f1475c'
$oldVersion='0.4.3'
if([Version]$version -le [Version]$oldVersion){throw 'Use a strictly newer release candidate.'}
$tmp=[IO.Directory]::CreateTempSubdirectory("CanterlotUpdateUI-")
function BuildFixture([string]$label,[string]$revision) {
    $source=Join-Path $tmp.FullName "$label-source"
    $archive=Join-Path $tmp.FullName "$label.tar"
    $result=Join-Path $tmp.FullName "$label.exe"
    New-Item -ItemType Directory -Path $source | Out-Null
    git -C "$repo" archive --format=tar -o "$archive" $revision
    tar.exe -xf "$archive" -C "$source"
    $updates=Join-Path $source 'desktop/DesktopUpdates.cs'
    $code=[IO.File]::ReadAllText($updates)
    $pattern='readonly HttpClient http=new\(new HttpClientHandler\{[^\r\n]*\}\)\{Timeout=TimeSpan.FromMinutes\(2\)\};'
    if([regex]::Matches($code,$pattern).Count -ne 1){throw "Unexpected update transport declaration: $label"}
    [IO.File]::WriteAllText($updates,[regex]::Replace($code,$pattern,'readonly HttpClient http=UpdateFeedFixture.Create();'),[Text.UTF8Encoding]::new($false))
    Copy-Item "$PSScriptRoot/UpdateFeedFixture.cs.txt" (Join-Path $source 'desktop/UpdateFeedFixture.cs')
    # Both instrumented apps identify as the same 0.4.3; each has its own actual outer MVID.
    # This leaves production updater logic, UI, launcher and real release target untouched.
    $proj=Join-Path $source 'desktop/Canterlot.csproj'
    [IO.File]::WriteAllText($proj,([IO.File]::ReadAllText($proj) -replace '<Version>[^<]+</Version>',"<Version>$oldVersion</Version>"))
    $launch=Join-Path $source 'desktop/pack/Launch.cs'
    [IO.File]::WriteAllText($launch,([IO.File]::ReadAllText($launch) -replace 'AssemblyVersion\("[^"]+"\)',"AssemblyVersion(`"$oldVersion.0`")" -replace 'AssemblyFileVersion\("[^"]+"\)',"AssemblyFileVersion(`"$oldVersion.0`")"))
    $env:NODE_PATH="$repo/desktop/node_modules"
    & "$source/desktop/Portable.ps1" -Core $core -Out $result | Out-Host
    if([Reflection.AssemblyName]::GetAssemblyName($result).Version.ToString(3) -cne $oldVersion){throw "Wrong fixture version: $label"}
    return $result
}
$initialHash=(Get-FileHash -LiteralPath $real -Algorithm SHA256).Hash
try {
    $PSNativeCommandUseErrorActionPreference=$false
    git -C "$repo" cat-file -e "$oldCommit^{commit}" 2>$null
    $needHistory=$LASTEXITCODE -ne 0
    $PSNativeCommandUseErrorActionPreference=$true
    if($needHistory){git -C "$repo" fetch --depth 1 origin $oldCommit}
    $old=BuildFixture baseline $oldCommit
    $fixed=BuildFixture fixed HEAD
    Set-Location -LiteralPath $repo
    node desktop/tests/portable-update-ui.cjs $old $fixed $real $version $initialHash $tmp.FullName
    if((Get-FileHash -LiteralPath $real -Algorithm SHA256).Hash -cne $initialHash){throw 'Production EXE changed while running fixture'}
}finally{
    Set-Location -LiteralPath $repo
    if($tmp.Exists){$tmp.Delete($true)}
}
