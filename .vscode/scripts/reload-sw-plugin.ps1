# Hot reload: build core to staging (default OutputPath) + deploy slot + reload
param(
    [switch]$SkipBuild,
    [switch]$BuildLoader,
    [switch]$LegacyToggle,
    [switch]$SkipReload
)

$userDotnet = Join-Path $env:USERPROFILE '.dotnet'
if ((Test-Path -LiteralPath (Join-Path $userDotnet 'dotnet.exe') -PathType Leaf) -and
    ($env:Path -notlike "$userDotnet;*")) {
    $env:Path = "$userDotnet;$env:Path"
}

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$loaderProj = Join-Path $repoRoot 'csharp_sw\sw_plugin_loader\sw_plugin_loader.csproj'
$coreProj = Join-Path $repoRoot 'csharp_sw\sw_plugin\sw_plugin.csproj'
$stagingDir = Join-Path $repoRoot 'csharp_sw\sw_plugin\bin\hotreload_staging'
$deployScript = Join-Path $PSScriptRoot 'deploy-core-slot.ps1'

function Write-Step([string]$text) {
    Write-Host ''
    Write-Host "==> $text" -ForegroundColor Cyan
}

Write-Host '============================================' -ForegroundColor Yellow
Write-Host ' SW plugin hot reload (Loader + core slot)' -ForegroundColor Yellow
Write-Host '============================================' -ForegroundColor Yellow

if ($BuildLoader) {
    Write-Step 'dotnet build sw_plugin_loader'
    dotnet build $loaderProj -c Debug 2>&1 | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw 'Loader build failed. Close SolidWorks if sw_plugin_loader.dll is locked.'
    }
}

if (-not $SkipBuild) {
    Write-Step 'dotnet build sw_plugin (Debug -> hotreload_staging, auto hot reload via PostBuild)'
    dotnet build $coreProj -c Debug 2>&1 | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Core plugin build failed' }
    exit $LASTEXITCODE
}

if (-not (Test-Path -LiteralPath (Join-Path $stagingDir 'sw_plugin.dll'))) {
    throw "Staging output missing: $stagingDir\sw_plugin.dll"
}

Write-Step 'Deploy slot only (-SkipBuild)'
$deployArgs = @{
    PluginSourceDir = $stagingDir
}
if ($SkipReload) { $deployArgs.SkipReload = $true }
& $deployScript @deployArgs

if ($LegacyToggle) {
    Write-Host 'LegacyToggle: manually uncheck/recheck add-in in SolidWorks.' -ForegroundColor Yellow
}
