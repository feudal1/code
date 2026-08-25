param(
    [string]$SettingsPath = (Join-Path $PSScriptRoot '..\settings.json')
)

$ErrorActionPreference = 'Stop'

$running = Get-Process -Name acad -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $running) {
    Write-Error 'AutoCAD (acad) is not running. Start AutoCAD first or use the build-and-launch configuration.'
    exit 1
}

$processId = $running.Id
Write-Host "AutoCAD PID: $processId"

if (-not (Test-Path -LiteralPath $SettingsPath)) {
    $examplePath = Join-Path (Split-Path -Parent $SettingsPath) 'settings.example.json'
    if (Test-Path -LiteralPath $examplePath) {
        Copy-Item -LiteralPath $examplePath -Destination $SettingsPath
    } else {
        Set-Content -LiteralPath $SettingsPath -Value "{}" -Encoding UTF8
    }
}

$content = Get-Content -LiteralPath $SettingsPath -Raw -Encoding UTF8
if ([string]::IsNullOrEmpty($content)) {
    $content = '{}'
}
if ($content -match '"autocad\.debugProcessId"\s*:') {
    $content = [regex]::Replace(
        $content,
        '"autocad\.debugProcessId"\s*:\s*(\d+|""|null)',
        "`"autocad.debugProcessId`": $processId"
    )
}
else {
    $insertion = "    `"autocad.debugProcessId`": $processId,"
    $content = [regex]::Replace($content, '\A(\s*\{)', "`${1}`n$insertion")
}

Set-Content -LiteralPath $SettingsPath -Value $content -Encoding UTF8 -NoNewline
exit 0
