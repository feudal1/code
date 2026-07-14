# Deploy sw_plugin build output to a new core slot and optionally trigger hot reload.
param(
    [Parameter(Mandatory = $true)]
    [string]$PluginSourceDir,
    [string]$DependencySourceDir = '',
    [switch]$SkipReload,
    [switch]$Quick,
    [int]$WaitTimeoutSec = 0
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$hostDir = Join-Path $repoRoot 'csharp_sw\sw_plugin\bin\Debug\net48'
$coreRoot = Join-Path $hostDir 'core'
$bridgeScript = Join-Path $repoRoot '.vscode\scripts\sw-bridge-request.ps1'

if ([string]::IsNullOrWhiteSpace($DependencySourceDir)) {
    $DependencySourceDir = $coreRoot
}

function Resolve-DirPath([string]$path) {
    $p = ($path -replace '[\\/]+$','').Trim()
    if ([string]::IsNullOrWhiteSpace($p)) {
        throw 'Empty directory path'
    }
    if (-not (Test-Path -LiteralPath $p)) {
        throw "Directory not found: $p"
    }
    return [System.IO.Path]::GetFullPath($p)
}

$PluginSourceDir = Resolve-DirPath $PluginSourceDir

if (-not (Test-Path -LiteralPath $DependencySourceDir)) {
    New-Item -ItemType Directory -Path $DependencySourceDir -Force | Out-Null
}
$DependencySourceDir = Resolve-DirPath $DependencySourceDir

if (-not (Test-Path -LiteralPath $coreRoot)) {
    New-Item -ItemType Directory -Path $coreRoot -Force | Out-Null
}

if (-not (Test-Path -LiteralPath (Join-Path $PluginSourceDir 'sw_plugin.dll'))) {
    throw "No sw_plugin.dll in: $PluginSourceDir"
}

$slotId = Get-Date -Format 'yyyyMMddHHmmssfff'
$slotDir = Join-Path $coreRoot $slotId
New-Item -ItemType Directory -Path $slotDir -Force | Out-Null

Get-ChildItem -LiteralPath $DependencySourceDir -File | ForEach-Object {
    if ($_.Name -eq 'active.txt' -or $_.Name -eq 'reload.request') {
        return
    }
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $slotDir $_.Name) -Force
}

Get-ChildItem -LiteralPath $PluginSourceDir -File | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $slotDir $_.Name) -Force
}

# System.Data.SQLite 原生库：NuGet 默认在 x64/ 子目录，LoadFrom 宿主需在 slot 根目录
$interopRoot = Join-Path $PluginSourceDir 'SQLite.Interop.dll'
$interopX64 = Join-Path $PluginSourceDir 'x64\SQLite.Interop.dll'
if (Test-Path -LiteralPath $interopRoot) {
    Copy-Item -LiteralPath $interopRoot -Destination (Join-Path $slotDir 'SQLite.Interop.dll') -Force
} elseif (Test-Path -LiteralPath $interopX64) {
    Copy-Item -LiteralPath $interopX64 -Destination (Join-Path $slotDir 'SQLite.Interop.dll') -Force
}

Set-Content -LiteralPath (Join-Path $coreRoot 'active.txt') -Value $slotId -Encoding UTF8
Set-Content -LiteralPath (Join-Path $coreRoot 'reload.request') -Value (Get-Date -Format 'O') -Encoding UTF8

# Slot GC：保留最近 5 个 slot 目录 + 始终保留 active 指向的那个（避免 core/ 无限堆积导致 FSW 漏事件）
$keepCount = 5
$activeId = ''
if (Test-Path -LiteralPath (Join-Path $coreRoot 'active.txt')) {
    $activeId = (Get-Content -LiteralPath (Join-Path $coreRoot 'active.txt') -Raw).Trim()
}
$allSlots = Get-ChildItem -LiteralPath $coreRoot -Directory | Sort-Object Name -Descending
$toDelete = $allSlots | Select-Object -Skip $keepCount | Where-Object { $_.Name -ne $activeId }
$pruned = 0
foreach ($d in $toDelete) {
    try {
        Remove-Item -LiteralPath $d.FullName -Recurse -Force -ErrorAction Stop
        $pruned++
    } catch {
        # SW 进程可能仍持有 dll 句柄 / 杀软锁文件 → 跳过，下轮再试
    }
}
if ($pruned -gt 0) {
    Write-Host ("Pruned {0} old slot(s) (kept $keepCount + active)" -f $pruned) -ForegroundColor DarkGray
}
Write-Host "Deployed slot $slotId -> $slotDir" -ForegroundColor Green

if ($SkipReload) {
    return
}

function Test-BridgeAlive {
    try {
        $resp = & $bridgeScript '{"action":"ping"}' 2>$null | ConvertFrom-Json
        return [bool]$resp.success
    } catch { return $false }
}

if (Test-BridgeAlive) {
    try {
        $resp = & $bridgeScript '{"action":"reload_plugin"}' | ConvertFrom-Json
        if ($resp.success) {
            Write-Host $resp.message -ForegroundColor Green
            $info = & $bridgeScript '{"action":"get_plugin_host_info"}' | ConvertFrom-Json
            Write-Host $info.message -ForegroundColor Cyan
            return
        }
        Write-Host $resp.message -ForegroundColor Yellow
    } catch {
        Write-Host "reload_plugin failed: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

if ($Quick) {
    return
}

if ($WaitTimeoutSec -le 0) {
    Write-Host 'Slot ready; reload.request written (Loader will pick up).' -ForegroundColor DarkGray
    return
}

$deadline = (Get-Date).AddSeconds($WaitTimeoutSec)
while ((Get-Date) -lt $deadline) {
    if (Test-BridgeAlive) {
        $info = & $bridgeScript '{"action":"get_plugin_host_info"}' | ConvertFrom-Json
        if ($info.success) {
            Write-Host ('Bridge OK: ' + $info.message) -ForegroundColor Green
            return
        }
    }
    Start-Sleep -Milliseconds 800
}

Write-Host "WARN: slot $slotId deployed; bridge not ready. Toggle add-in in SolidWorks if needed." -ForegroundColor Yellow
