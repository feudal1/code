param(
    [string]$CaxaExe = $env:CAXA_EXE
)

$ErrorActionPreference = 'Stop'

$candidates = @(
    $CaxaExe,
    'D:\my_programs\2015\bin64\CDRAFT_M.exe'
) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique

$caxaExePath = $null
foreach ($candidate in $candidates) {
    if (Test-Path -LiteralPath $candidate) {
        $caxaExePath = $candidate
        break
    }
}

if (-not $caxaExePath) {
    Write-Error 'CDRAFT_M.exe not found. Set CAXA_EXE env var or install CAXA 2015.'
    exit 1
}

$bridgeUrl = ($env:CAXA_BRIDGE_URL ?? 'http://127.0.0.1:8791').TrimEnd('/')

function Test-CaxaBridge {
    try {
        $body = [Text.Encoding]::UTF8.GetBytes('{"action":"ping"}')
        $r = Invoke-RestMethod -Uri "$bridgeUrl/" -Method POST -ContentType 'application/json; charset=utf-8' -Body $body -TimeoutSec 3
        return [bool]$r.success
    }
    catch {
        return $false
    }
}

$running = Get-Process -Name CDRAFT_M -ErrorAction SilentlyContinue | Select-Object -First 1
if ($running) {
    Write-Host "CAXA already running (PID $($running.Id))."
}
else {
    Write-Host "Starting CAXA: $caxaExePath"
    Start-Process -FilePath $caxaExePath | Out-Null
}

for ($i = 0; $i -lt 120; $i++) {
    if (Test-CaxaBridge) {
        Write-Host "CAXA command bridge ready at $bridgeUrl"
        exit 0
    }
    Start-Sleep -Seconds 1
}

Write-Error "CAXA command bridge not ready after 120 seconds. CRXLOAD mycaxa.crx if needed."
exit 1
