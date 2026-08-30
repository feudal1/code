Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Test-PtoolsBridgeHealthy {
    param([int]$Port)
    try {
        $response = Invoke-RestMethod `
            -Uri "http://127.0.0.1:$Port/" `
            -Method Post `
            -ContentType "application/json" `
            -Body '{"action":"ping"}' `
            -TimeoutSec 3
        return ($response.success -eq $true)
    } catch {
        return $false
    }
}

function Resolve-PtoolsPythonExe {
    param([string]$MyPythonDir)
    $venvPy = Join-Path -Path $MyPythonDir -ChildPath ".venv\Scripts\python.exe"
    if (Test-Path -LiteralPath $venvPy) {
        return $venvPy
    }
    $py = Get-Command python -ErrorAction SilentlyContinue
    if ($py) {
        return $py.Source
    }
    return $null
}

$port = 8790
if (Test-PtoolsBridgeHealthy -Port $port) {
    Write-Host "ptools 命令桥已在 127.0.0.1:$port 就绪。"
    exit 0
}

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$myPython = Join-Path -Path $repoRoot -ChildPath "my_python"
if (-not (Test-Path -LiteralPath $myPython)) {
    Write-Error "未找到 my_python：$myPython"
    exit 1
}

$pythonExe = Resolve-PtoolsPythonExe -MyPythonDir $myPython
if (-not $pythonExe) {
    Write-Error "未找到 Python。请先安装 Python 3.10+ 并加入 PATH。"
    exit 1
}

$venvPy = Join-Path -Path $myPython -ChildPath ".venv\Scripts\python.exe"
$needsSetup = -not (Test-Path -LiteralPath $venvPy)
if (-not $needsSetup) {
    & $venvPy -c "import typer" 2>$null
    $needsSetup = $LASTEXITCODE -ne 0
}
if ($needsSetup) {
    $setupScript = Join-Path -Path $myPython -ChildPath "setup_venv.ps1"
    if (-not (Test-Path -LiteralPath $setupScript)) {
        Write-Error "未找到虚拟环境安装脚本：$setupScript"
        exit 1
    }
    Write-Host "正在创建或修复 Python 虚拟环境，并安装 ptools 依赖…"
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $setupScript
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $venvPy)) {
        Write-Error "Python 虚拟环境或依赖安装失败，请查看上方安装日志。"
        exit 1
    }
}
$pythonExe = $venvPy

Write-Host "后台启动 ptools 命令桥 → http://127.0.0.1:$port/ …"
$startInfo = @{
    FilePath = $pythonExe
    ArgumentList = @("-m", "ptools.command_bridge_server")
    WorkingDirectory = $myPython
    WindowStyle = "Minimized"
}
Start-Process @startInfo | Out-Null
