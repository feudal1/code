$ErrorActionPreference = 'Stop'

# 1) 停掉任何还在跑的 dev:desktop
Write-Host "==> Stopping any running dev:desktop / kill 8787" -ForegroundColor Cyan
Get-Process -Name node -ErrorAction SilentlyContinue | Where-Object {
    $_.CommandLine -match 'dev:desktop|chat-proxy|vite' -or
    (Get-CimInstance Win32_Process -Filter "ProcessId = $($_.Id)" -ErrorAction SilentlyContinue).CommandLine -match 'dev:desktop|chat-proxy|vite'
} | ForEach-Object {
    Write-Host "  killing pid=$($_.Id)" -ForegroundColor DarkGray
    Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
}
$port8787 = Get-NetTCPConnection -LocalPort 8787 -ErrorAction SilentlyContinue
if ($port8787) {
    foreach ($c in $port8787) {
        Write-Host "  killing pid=$($c.OwningProcess) on :8787" -ForegroundColor DarkGray
        Stop-Process -Id $c.OwningProcess -Force -ErrorAction SilentlyContinue
    }
}

# 2) 确认 Z: 映射还在;不在就重建
if (-not (Get-PSDrive Z -ErrorAction SilentlyContinue)) {
    Write-Host "==> Remapping Z:" -ForegroundColor Cyan
    net use Z: '\\vmware-host\Shared Folders\E\code\code' /persistent:yes | Out-Null
}

# 3) 准备本地 node_modules 目录 + junction
$repoZ      = 'Z:\my_typescript'
$localMmDir = 'C:\code\my_typescript\node_modules'
$localRoot  = 'C:\code\my_typescript'

if (-not (Test-Path $localRoot)) {
    New-Item -ItemType Directory -Force -Path $localRoot | Out-Null
}

# 清理旧的(可能是不完整的 install)
if (Test-Path $localMmDir) {
    Write-Host "==> Removing old local node_modules at $localMmDir" -ForegroundColor Cyan
    Remove-Item -Recurse -Force $localMmDir -ErrorAction SilentlyContinue
}
New-Item -ItemType Directory -Force -Path $localMmDir | Out-Null

# 清掉旧的 junction(如果存在且不是目录,或者指向别处)
$existing = Get-Item $repoZ -ErrorAction SilentlyContinue
$nmInRepo = Join-Path $repoZ 'node_modules'
if (Test-Path $nmInRepo) {
    $item = Get-Item $nmInRepo -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        Write-Host "==> Removing old junction at Z:\my_typescript\node_modules" -ForegroundColor Cyan
        cmd /c rmdir "$nmInRepo"
    } elseif ($item.PSIsContainer) {
        Write-Host "==> Z:\my_typescript\node_modules is a real dir, removing it (was incomplete?)" -ForegroundColor Yellow
        Remove-Item -Recurse -Force $nmInRepo
    }
}

# 4) 建 junction
Write-Host "==> mklink /J Z:\my_typescript\node_modules -> $localMmDir" -ForegroundColor Cyan
cmd /c mklink /J "$nmInRepo" "$localMmDir"
if ($LASTEXITCODE -ne 0) {
    throw "mklink failed (exit $LASTEXITCODE). Run PowerShell as Administrator or pick a path junction can create."
}

# 5) npm install(走 Z:,写到本地)
Write-Host "==> cd $repoZ && npm install" -ForegroundColor Cyan
Set-Location $repoZ
npm install --no-audit --no-fund
if ($LASTEXITCODE -ne 0) {
    throw "npm install failed (exit $LASTEXITCODE). See output above."
}

# 6) 验证关键依赖
foreach ($p in @('react', 'react-dom', 'vite', 'electron')) {
    if (-not (Test-Path (Join-Path $localMmDir $p 'package.json'))) {
        throw "依赖未就位: $p 缺失。重新跑 install 或检查网络。"
    }
}
Write-Host "==> node_modules OK (react/react-dom/vite/electron 都在)" -ForegroundColor Green

# 7) 起 dev:desktop
Write-Host "==> npm run dev:desktop" -ForegroundColor Cyan
npm run dev:desktop