param(
    [string]$SolidWorksExe = $env:SOLIDWORKS_EXE
)

$ErrorActionPreference = 'Stop'

$candidates = @(
    $SolidWorksExe,
    "${env:ProgramFiles}\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe",
    "D:\sw\SOLIDWORKS\SLDWORKS.exe"
) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique

$swExe = $null
foreach ($candidate in $candidates) {
    if (Test-Path -LiteralPath $candidate) {
        $swExe = $candidate
        break
    }
}

if (-not $swExe) {
    Write-Error "SLDWORKS.exe not found. Set solidworks.exePath in .vscode/settings.json or SOLIDWORKS_EXE env var."
    exit 1
}

$resolvePidScript = Join-Path $PSScriptRoot 'resolve-solidworks-pid.ps1'

$running = Get-Process -Name SLDWORKS -ErrorAction SilentlyContinue | Select-Object -First 1
if ($running) {
    Write-Host "SolidWorks already running (PID $($running.Id))."
    & $resolvePidScript
    exit $LASTEXITCODE
}

Write-Host "Starting SolidWorks: $swExe"
Start-Process -FilePath $swExe | Out-Null

for ($i = 0; $i -lt 90; $i++) {
    Start-Sleep -Seconds 1
    $running = Get-Process -Name SLDWORKS -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($running) {
        Write-Host "SolidWorks started (PID $($running.Id)). Waiting for CLR host..."
        Start-Sleep -Seconds 5
        & $resolvePidScript
        exit $LASTEXITCODE
    }
}

Write-Error "SolidWorks startup timed out after 90 seconds."
exit 1
