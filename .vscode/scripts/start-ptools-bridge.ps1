Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Test-TcpPortListening {
    param([int]$Port)
    try {
        $client = New-Object System.Net.Sockets.TcpClient
        $client.Connect("127.0.0.1", $Port)
        $client.Close()
        return $true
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
if (Test-TcpPortListening -Port $port) {
    Write-Host "ptools 命令桥已在 127.0.0.1:$port 监听。"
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
    Write-Error "未找到 Python。请在 my_python 运行 .\setup_venv.ps1 创建 .venv。"
    exit 1
}

try {
    npx --yes kill-port $port 2>$null | Out-Null
} catch {}

Write-Host "后台启动 ptools 命令桥 → http://127.0.0.1:$port/ …"
Start-Process `
    -FilePath $pythonExe `
    -ArgumentList @("-m", "ptools.command_bridge_server") `
    -WorkingDirectory $myPython `
    -WindowStyle Minimized `
    | Out-Null
