#Requires -Version 7.4
param([Parameter(Mandatory)][string]$SourceRoot,[Parameter(Mandatory)][string]$Package)
$ErrorActionPreference='Stop'
$source=Join-Path $SourceRoot notices
$lockPath=Join-Path $source NOTICE-LOCK.json
$records=Get-Content -LiteralPath $lockPath -Raw | ConvertFrom-Json -AsHashtable
if($records.Count -lt 1){throw 'Empty third-party notice lock'}
$inventory=@{}
$docs=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach($r in $records){
    if($inventory.ContainsKey($r.package) -or $r.docs.Count -lt 1){throw "Missing or duplicate notice entry: $($r.package)"}
    $inventory[$r.package]=$r
    foreach($d in $r.docs){
        if($d.file -notmatch '^[a-zA-Z0-9._/-]+$' -or $d.file.Split('/') -contains '..' -or !($d.file.StartsWith($r.package+'/')) -or !$docs.Add($d.file)){throw "Invalid notice path: $($d.file)"}
        $path=Join-Path $source $d.file
        if((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -ne $d.sha256){throw "Notice hash mismatch: $($d.file)"}
    }
}
$observed=@{}
$assemblyNames=@{}
foreach($file in Get-ChildItem -LiteralPath $Package -Recurse -Filter '*.deps.json' -File){
    $manifest=Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json -AsHashtable
    foreach($lib in $manifest.libraries.Keys){
        $kind=$manifest.libraries[$lib].type
        if($kind -notin @('package','project')){throw "Unexpected included runtime or dependency: $lib"}
        if($kind -eq 'package'){
            if(!$inventory.ContainsKey($lib) -or !($manifest.libraries[$lib].sha512 -ceq "sha512-$($inventory[$lib].contentHash)")){throw "Unreviewed dependency/version/content hash: $lib"}
            $observed[$lib]=$true
        }
    }
    # Record declared runtime files in the exact deps target for each output directory.
    $target=$manifest.targets[$manifest.runtimeTarget.name]
    foreach($lib in $target.Keys){
        foreach($key in @('runtime','native')){
            if($target[$lib].Contains($key)){
                foreach($item in $target[$lib][$key].Keys){
                    $dst=Join-Path $file.DirectoryName ([IO.Path]::GetFileName($item))
                    $assemblyNames[[IO.Path]::GetFullPath($dst)]=$lib
                }
            }
        }
    }
}
# Apphost is the only SDK native executable shipped; version is pinned by global.json and
# runtime version metadata. Win-x64 runtime pack itself is not shipped.
$apphost='Microsoft.NETCore.App.Host.win-x64/10.0.16'
if(!$inventory.ContainsKey($apphost)){throw 'Missing Windows apphost notice'}
$observed[$apphost]=$true
foreach($name in $inventory.Keys){if(!$observed.ContainsKey($name)){throw "Audited dependency not in built package; review inventory: $name"}}
foreach($file in Get-ChildItem -LiteralPath $Package -Recurse -Filter '*.dll' -File){
    if(!$assemblyNames.ContainsKey($file.FullName)){throw "Unmapped DLL: $($file.Name)"}
    $stream=[IO.File]::OpenRead($file.FullName)
    $reader=[System.Reflection.PortableExecutable.PEReader]::new($stream)
    try{
       if(!$reader.HasMetadata){throw "Native DLL detected in framework-dependent package: $($file.Name)"}
    } finally { $reader.Dispose();$stream.Dispose() }
}
foreach($file in Get-ChildItem -LiteralPath $Package -Filter '*.exe' -Recurse -File){
    $rel=[IO.Path]::GetRelativePath($Package,$file.FullName).Replace('\','/')
    if($rel -notin @('Canterlot.Studio.exe','Canterlot.UpdateHelper.exe','core-host/Harmony.ConexyHost.exe') -or $file.Length -gt 524288){throw "Unexpected executable or bundled single-file runtime: $rel"}
}
$dest=Join-Path $Package notices
[IO.Directory]::CreateDirectory($dest)|Out-Null
foreach($notice in $docs){
    $output=Join-Path $dest $notice
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output))|Out-Null
    Copy-Item -LiteralPath (Join-Path $source $notice) -Destination $output
}
Copy-Item -LiteralPath $lockPath -Destination $dest
$observed.Keys|Sort-Object|Set-Content -LiteralPath (Join-Path $Package DEPENDENCIES.txt) -Encoding utf8NoBOM
Write-Output "Verified $($observed.Count) dependency records, $($docs.Count) license/notice texts; managed dependency DLLs only, no bundled native runtime"
