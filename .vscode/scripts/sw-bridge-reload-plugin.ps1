# Bridge reload_plugin + get_plugin_host_info; falls back to reload.request when bridge is down
param(
    [string]$Uri = "http://127.0.0.1:8789",
    [int]$HostInfoRetrySec = 15
)

$ErrorActionPreference = 'Stop'

$bridgeScript = Join-Path $PSScriptRoot 'sw-bridge-request.ps1'
$coreRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\csharp_sw\sw_plugin\bin\Debug\net48\core')).Path

function Test-BridgeAlive {
    try {
        & $bridgeScript '{"action":"ping"}' -Uri $Uri | Out-Null
        return $true
    } catch {
        return $false
    }
}

function Invoke-Bridge([string]$jsonBody) {
    & $bridgeScript $jsonBody -Uri $Uri
}

function Write-ReloadRequestFallback {
    $activeFile = Join-Path $coreRoot 'active.txt'
    $reloadFile = Join-Path $coreRoot 'reload.request'
    if (-not (Test-Path -LiteralPath $activeFile)) {
        Write-Host "No active.txt under $coreRoot" -ForegroundColor Red
        Write-Host "Run launch: SW plugin build and hot reload first." -ForegroundColor Yellow
        return $false
    }

    $slot = (Get-Content -LiteralPath $activeFile -Raw).Trim()
    Set-Content -LiteralPath $reloadFile -Value (Get-Date -Format 'O') -Encoding UTF8
    Write-Host "Bridge down. Wrote reload.request for slot: $slot" -ForegroundColor Yellow
    Write-Host ""
    Write-Host "In SolidWorks (pick one):" -ForegroundColor Cyan
    Write-Host "  1. Right-click graphics area -> any plugin menu item (triggers Loader reload)"
    Write-Host "  2. Or wait ~5s for Loader file watcher"
    Write-Host "  3. Or restart SolidWorks"
    Write-Host ""
    Write-Host "Then run this script again to verify ping, or run bend dim in SW."
    return $true
}

if (-not (Test-BridgeAlive)) {
    Write-Host "8789 bridge not reachable (SolidWorks plugin HTTP server not listening)." -ForegroundColor Yellow
    $sw = Get-Process -Name SLDWORKS -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $sw) {
        Write-Host "SolidWorks is not running. Start SW first, then run:" -ForegroundColor Red
        Write-Host "  launch: SW plugin build launch and attach" -ForegroundColor Cyan
        exit 1
    }
    Write-Host "SolidWorks PID $($sw.Id) is running but bridge is off (common after reload)." -ForegroundColor Yellow
    if (-not (Write-ReloadRequestFallback)) { exit 1 }
    exit 0
}

Write-Host '==> reload_plugin' -ForegroundColor Cyan
try {
    Invoke-Bridge '{"action":"reload_plugin"}'
} catch {
    Write-Host "reload_plugin failed: $($_.Exception.Message)" -ForegroundColor Red
    Write-ReloadRequestFallback | Out-Null
    exit 1
}

Write-Host ''
Write-Host '==> get_plugin_host_info (retry; bridge may drop briefly)' -ForegroundColor Cyan
$deadline = (Get-Date).AddSeconds($HostInfoRetrySec)
$lastErr = ''
while ((Get-Date) -lt $deadline) {
    try {
        Invoke-Bridge '{"action":"get_plugin_host_info"}'
        exit 0
    } catch {
        $lastErr = $_.Exception.Message
        Start-Sleep -Milliseconds 800
    }
}

Write-Host "get_plugin_host_info timed out (${HostInfoRetrySec}s): $lastErr" -ForegroundColor Yellow
Write-Host 'reload may have succeeded; click your SW command once more or check core/active.txt' -ForegroundColor Yellow
Write-ReloadRequestFallback | Out-Null
exit 0
