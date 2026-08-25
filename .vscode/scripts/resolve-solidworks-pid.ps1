param(
    [string]$SettingsPath = (Join-Path $PSScriptRoot '..\settings.json')
)

$ErrorActionPreference = 'Stop'

$running = Get-Process -Name SLDWORKS -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $running) {
    Write-Error 'SLDWORKS is not running. Start SolidWorks first or use the build-and-launch configuration.'
    exit 1
}

$processId = $running.Id
Write-Host "SolidWorks PID: $processId"

if (-not (Test-Path -LiteralPath $SettingsPath)) {
    $examplePath = Join-Path (Split-Path -Parent $SettingsPath) 'settings.example.json'
    if (Test-Path -LiteralPath $examplePath) {
        Copy-Item -LiteralPath $examplePath -Destination $SettingsPath
    } else {
        Set-Content -LiteralPath $SettingsPath -Value "{}" -Encoding UTF8
    }
}

$content = Get-Content -LiteralPath $SettingsPath -Raw -Encoding UTF8
if ($content -match '"solidworks\.debugProcessId"\s*:') {
    $content = [regex]::Replace(
        $content,
        '"solidworks\.debugProcessId"\s*:\s*(\d+|""|null)',
        "`"solidworks.debugProcessId`": $processId"
    )
}
else {
    $insertion = "    `"solidworks.debugProcessId`": $processId,"
    $content = [regex]::Replace($content, '\A(\s*\{)', "`${1}`n$insertion")
}

Set-Content -LiteralPath $SettingsPath -Value $content -Encoding UTF8 -NoNewline
exit 0
