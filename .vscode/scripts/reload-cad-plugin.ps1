# Hot reload: build (full cad.sln via build-cad-plugin.ps1) + deploy slot + reload
param(
    [switch]$SkipBuild,
    [switch]$SkipReload
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$stagingDir = Join-Path $repoRoot 'csharp_cad\cad_plugin\bin\hotreload_staging'
$deployScript = Join-Path $PSScriptRoot 'deploy-cad-core-slot.ps1'
$buildScript = Join-Path $PSScriptRoot 'build-cad-plugin.ps1'

function Write-Step([string]$text) {
    Write-Host ''
    Write-Host "==> $text" -ForegroundColor Cyan
}

Write-Host '============================================' -ForegroundColor Yellow
Write-Host ' CAD plugin hot reload (Loader + core slot)' -ForegroundColor Yellow
Write-Host '============================================' -ForegroundColor Yellow

if (-not $SkipBuild) {
    Write-Step 'build-cad-plugin.ps1 (cad.sln: contracts + core + loader; AutoCAD 锁定时回退 core-only)'
    & $buildScript
    if ($LASTEXITCODE -ne 0) { throw 'CAD plugin build failed' }
    exit $LASTEXITCODE
}

if (-not (Test-Path -LiteralPath (Join-Path $stagingDir 'cad_plugin.dll'))) {
    throw "Staging output missing: $stagingDir\cad_plugin.dll"
}

Write-Step 'Deploy slot only (-SkipBuild)'
$deployArgs = @{
    PluginSourceDir = $stagingDir
}
if ($SkipReload) { $deployArgs.SkipReload = $true }
& $deployScript @deployArgs
