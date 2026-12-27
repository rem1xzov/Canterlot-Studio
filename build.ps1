$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
if (-not (Test-Path core/.upstream/.source-revision)) {
    throw 'Build needs an authorized pinned upstream checkout. See README.md; run core/fetch.py --checkout ../ConexyAI-pinned --prepare first.'
}
py -3.12 core/build.py --restore
if ($LASTEXITCODE) { throw 'Conexy host build failed' }
.\start.cmd --setup
if ($LASTEXITCODE) { throw 'Python dependency setup failed' }
Write-Host 'Canterlot Studio source build ready. Run start.cmd.'
