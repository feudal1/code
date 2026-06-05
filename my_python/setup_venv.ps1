# Create .venv under my_python and install requirements.txt
# Usage:  .\setup_venv.ps1
# Full:   .\setup_venv.ps1 -Full

param(
    [switch]$Full
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

Set-Location -LiteralPath $PSScriptRoot

$py = Get-Command python -ErrorAction SilentlyContinue
if (-not $py) {
    Write-Error "python not found. Install Python 3.10+ and add to PATH."
    exit 1
}

$ver = & $py.Source -c "import sys; print(sys.version_info[0], sys.version_info[1])"
$parts = $ver.Trim().Split(" ", [StringSplitOptions]::RemoveEmptyEntries)
if ($parts.Count -lt 2) {
    Write-Error "Cannot read Python version."
    exit 1
}
$major = [int]$parts[0]
$minor = [int]$parts[1]
if ($major -lt 3 -or ($major -eq 3 -and $minor -lt 10)) {
    Write-Error "Python 3.10+ required, got $major.$minor"
    exit 1
}

$venvDir = Join-Path $PSScriptRoot ".venv"
$venvPy = Join-Path $venvDir "Scripts\python.exe"
$venvPip = Join-Path $venvDir "Scripts\pip.exe"

if (-not (Test-Path -LiteralPath $venvPy)) {
    Write-Host "Creating venv: $venvDir" -ForegroundColor Cyan
    & $py.Source -m venv $venvDir
}

Write-Host "Upgrading pip..." -ForegroundColor DarkGray
& $venvPy -m pip install -U pip wheel setuptools

$req = if ($Full) { "requirements-full.txt" } else { "requirements.txt" }
$reqPath = Join-Path $PSScriptRoot $req
if (-not (Test-Path -LiteralPath $reqPath)) {
    Write-Error "Missing $req"
    exit 1
}

Write-Host "Installing $req ..." -ForegroundColor Cyan
# 忽略用户全局 pip 里可能失效的 extra-index（如南大镜像 404）
$env:PIP_CONFIG_FILE = "NUL"
$env:PIP_INDEX_URL = "https://mirrors.aliyun.com/pypi/simple/"
$env:PIP_EXTRA_INDEX_URL = ""
& $venvPip install --no-input -r $reqPath
if ($LASTEXITCODE -ne 0) {
    Write-Host "Retry with pypi.org ..." -ForegroundColor Yellow
    $env:PIP_INDEX_URL = "https://pypi.org/simple"
    & $venvPip install --no-input -r $reqPath
}
if ($LASTEXITCODE -ne 0) {
    Write-Error "pip install failed."
    exit 1
}

Write-Host ""
Write-Host "Done." -ForegroundColor Green
Write-Host "  Python: $venvPy"
Write-Host "  Bridge: $venvPy -m ptools.command_bridge_server"
Write-Host "  CLI:    $venvPy -m ptools.main list"
if (-not $Full) {
    Write-Host "  Optional full deps: .\setup_venv.ps1 -Full" -ForegroundColor DarkGray
}
