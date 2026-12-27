param([Parameter(Mandatory)][string]$Archive,[Parameter(Mandatory)][string]$HashFile,[Parameter(Mandatory)][string]$Version)
$ErrorActionPreference='Stop'
$expected=([IO.File]::ReadAllText($HashFile).Trim() -split '\s+')
if($expected.Length -ne 2 -or $expected[0] -notmatch '^[a-f0-9]{64}$' -or $expected[1] -cne "Canterlot-Studio-$Version-win-x64.zip"){throw 'Unexpected SHA-256 record'}
$actual=(Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash.ToLowerInvariant()
if($actual -cne $expected[0]){throw 'Artifact bytes differ from tested archive'}
$zip=[IO.Compression.ZipFile]::OpenRead($Archive)
try{
 $entries=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
 foreach($e in $zip.Entries) {
    if($e.FullName.EndsWith('/')){continue}
    if(!$entries.Add($e.FullName) -or $e.FullName -match '(^/|\\|(?:^|/)\.\.(?:/|$)|:)'){throw "Invalid entry: $($e.FullName)"}
 }
 $marker=$zip.GetEntry('canterlot.install.json')
 if(!$marker -or $marker.Length -gt 1048576){throw 'Missing/invalid install manifest'}
 $reader=[IO.StreamReader]::new($marker.Open())
 try{$manifest=$reader.ReadToEnd()|ConvertFrom-Json}finally{$reader.Dispose()}
 [void]$entries.Remove('canterlot.install.json')
 if($manifest.product -cne 'CanterlotStudio' -or $manifest.version -cne $Version -or !$entries.SetEquals([string[]]$manifest.files)){throw 'Package tree differs from manifest'}
 if(!$entries.Contains('notices/NOTICE-LOCK.json') -or !$entries.Contains('Canterlot.UpdateHelper.runtimeconfig.json') -or !$entries.Contains('core-host/Harmony.ConexyHost.exe')){throw 'Incomplete release package'}
 foreach($name in $entries){if([IO.Path]::GetFileName($name) -in @('coreclr.dll','D3DCompiler_47_cor3.dll','vcruntime140_cor3.dll','wpfgfx_cor3.dll','PresentationNative_cor3.dll','hostfxr.dll','hostpolicy.dll')){throw "Bundled runtime not authorized for release: $name"}}
 Write-Output "Validated version $Version, $($entries.Count) files, SHA-256 $actual"
}finally{$zip.Dispose()}
