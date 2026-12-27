# Windows CI only. Builds a disposable, offline Studio app; never touches real installs.
[CmdletBinding()]
param([string]$Configuration='Release')
$ErrorActionPreference='Stop'
$root=Join-Path ([System.IO.Path]::GetTempPath()) ('canterlot-smoke-'+[guid]::NewGuid().ToString('N'))
$native=Split-Path -Parent $PSScriptRoot
$live=Join-Path $root 'Studio App'
$work=Join-Path $root ('.canterlot-update-'+[guid]::NewGuid().ToString('N'))
$stage=Join-Path $work 'new'
$helpers=Join-Path $root 'helpers'
$exitOK=$false
try {
    New-Item -ItemType Directory -Path $live,$stage,$helpers -Force | Out-Null
    # Match the actual release helper layout: framework-dependent apphost + exact companion set.
    & dotnet publish "$native/Canterlot.UpdateHelper/Canterlot.UpdateHelper.csproj" -c $Configuration -r win-x64 --self-contained false -p:DebugType=none -o $helpers
    if($LASTEXITCODE){throw 'Helper publish failed'}
    & dotnet publish "$PSScriptRoot/Canterlot.Update.SmokeApp.csproj" -c $Configuration -r win-x64 --self-contained false -o $live
    if($LASTEXITCODE){throw 'Fixture publish failed'}
    foreach($name in 'Canterlot.UpdateHelper.exe','Canterlot.UpdateHelper.dll','Canterlot.UpdateHelper.deps.json','Canterlot.UpdateHelper.runtimeconfig.json','Canterlot.Update.dll') {
        Copy-Item -LiteralPath (Join-Path $helpers $name) -Destination $live -Force
    }
    Copy-Item "$live/*" $stage -Recurse
    foreach($info in @(@{dir=$live;ver='1.0.0'},@{dir=$stage;ver='2.0.0'})) {
        $items=@(Get-ChildItem -LiteralPath $info.dir -File -Recurse | ForEach-Object {[IO.Path]::GetRelativePath($info.dir,$_.FullName).Replace('\','/')})
        $json=@{product='CanterlotStudio';version=$info.ver;files=$items}|ConvertTo-Json -Depth 4
        [IO.File]::WriteAllText((Join-Path $info.dir 'canterlot.install.json'),$json)
    }
    [IO.File]::WriteAllText((Join-Path $root 'profile.json'),'keep-me')
    $p=Start-Process -FilePath (Join-Path $live 'Canterlot.Studio.exe') -ArgumentList '--request-fixture-swap' -PassThru -Wait
    if($p.ExitCode){throw 'Initial fixture app failed'}
    $pidfile=Join-Path $root 'helper.pid'
    $helper=Get-Process -Id ([int]([IO.File]::ReadAllText($pidfile))) -ErrorAction SilentlyContinue
    if($helper -and !$helper.WaitForExit(105000)){
        # Stop only this disposable helper. Real app installations were never selected.
        $helper.Kill()
        throw 'Helper timed out'
    }
    # Depending on PowerShell's process-tree wait semantics, the relaunched app can still
    # be cleaning its staging files just after the swap helper exits. Bound this wait.
    $deadline=[DateTime]::UtcNow.AddSeconds(35)
    while((Test-Path $work) -and [DateTime]::UtcNow -lt $deadline){Start-Sleep -Milliseconds 100}
    $confirmed=[IO.File]::ReadAllText((Join-Path $root 'activation.json'))
    $marker=Get-Content (Join-Path $live 'canterlot.install.json') -Raw|ConvertFrom-Json
    if($confirmed -ne '2.0.0' -or $marker.version -ne '2.0.0' -or [IO.File]::ReadAllText((Join-Path $root 'profile.json')) -ne 'keep-me' -or (Test-Path $work)){throw 'Relaunch or cleanup not confirmed'}
    $exitOK=$true
    Write-Output 'PASS Windows: locked old app exits; framework-dependent helper swaps install; 2.0.0 relaunch acknowledges readiness; sibling profile preserved.'
} finally {
    if($exitOK){Remove-Item -LiteralPath $root -Recurse -Force}
    else {Write-Warning "Disposable fixture retained for diagnosis: $root"}
}
