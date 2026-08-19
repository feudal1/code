param(
    [string]$AutoCADExe = $env:AUTOCAD_EXE
)

$ErrorActionPreference = 'Stop'

$candidates = @(
    $AutoCADExe,
    "D:\cad\AutoCAD 2023\acad.exe",
    "${env:ProgramFiles}\Autodesk\AutoCAD 2023\acad.exe",
    "${env:ProgramFiles}\Autodesk\AutoCAD 2022\acad.exe",
    "D:\autocad\autocad\AutoCAD 2022\acad.exe"
) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique

$acadExe = $null
foreach ($candidate in $candidates) {
    if (Test-Path -LiteralPath $candidate) {
        $acadExe = $candidate
        break
    }
}

if (-not $acadExe) {
    Write-Error "acad.exe not found. Set AUTOCAD_EXE env var or install AutoCAD 2022."
    exit 1
}

$resolvePidScript = Join-Path $PSScriptRoot 'resolve-autocad-pid.ps1'

$running = Get-Process -Name acad -ErrorAction SilentlyContinue | Select-Object -First 1
if ($running) {
    Write-Host "AutoCAD already running (PID $($running.Id))."
    & $resolvePidScript
    exit $LASTEXITCODE
}

Write-Host "Starting AutoCAD: $acadExe"
Start-Process -FilePath $acadExe | Out-Null

for ($i = 0; $i -lt 90; $i++) {
    Start-Sleep -Seconds 1
    $running = Get-Process -Name acad -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($running) {
        Write-Host "AutoCAD started (PID $($running.Id)). Waiting for plugin host..."
        Start-Sleep -Seconds 5
        & $resolvePidScript
        exit $LASTEXITCODE
    }
}

Write-Error "AutoCAD startup timed out after 90 seconds."
exit 1
