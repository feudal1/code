# reload-caxa.ps1 - CAXA 插件热重载一条龙：编译 mycaxa.crx → 部署 core 槽 → 触发 caxa_loader 卸载旧版并加载新版
# 前置：CAXA 中已 CRXLOAD 过 caxa_loader.crx（一次性；此后热重载全自动）
param(
    [string]$Config = 'Debug-VS2026',
    [switch]$SkipBuild,
    [switch]$BuildOnly,
    [int]$LoaderPort = 8798,
    [int]$MycaxaPort = 8791,
    [int]$WaitTimeoutSec = 60
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$samplesDir = Join-Path $repoRoot 'my_caxa\ObjectCRX_Samples'
$projDir = Join-Path $samplesDir 'mycaxa'
$loaderProjDir = Join-Path $samplesDir 'caxa_loader'
$vcxproj = Join-Path $projDir 'mycaxa.vcxproj'
$loaderVcxproj = Join-Path $loaderProjDir 'caxa_loader.vcxproj'

# 与 b.bat 一致：直接编译 vcxproj，输出到各自工程目录 x64\<Config>
$outDir = Join-Path $projDir "x64\$Config"
$crxPath = Join-Path $outDir 'mycaxa.crx'
$loaderOutDir = Join-Path $loaderProjDir "x64\$Config"
$loaderCrxPath = Join-Path $loaderOutDir 'caxa_loader.crx'
# caxa_loader 监视的 core 根 = caxa_loader.crx 同目录 \core
$coreRoot = Join-Path $loaderOutDir 'core'

function Write-Step([string]$text) {
    Write-Host ''
    Write-Host "==> $text" -ForegroundColor Cyan
}

function Find-Msbuild {
    $candidates = @()
    $candidates += $env:MSBUILD_EXE_PATH
    $candidates += 'D:\vs\MSBuild\Current\Bin\MSBuild.exe'
    $candidates += 'F:\vsstudio\MSBuild\Current\Bin\MSBuild.exe'
    $candidates = @($candidates | Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and (Test-Path -LiteralPath $_) } | Select-Object -Unique)

    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path -LiteralPath $vswhere) {
        $vsPath = & $vswhere -latest -requires Microsoft.Component.MSBuild -property installationPath
        if ($vsPath) {
            $candidates += (Join-Path $vsPath 'MSBuild\Current\Bin\MSBuild.exe')
        }
    }

    foreach ($c in $candidates) {
        if ($c -and (Test-Path -LiteralPath $c)) { return $c }
    }

    $onPath = Get-Command msbuild -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }
    throw '未找到 MSBuild。请安装 Visual Studio 或 Build Tools（含 C++ 桌面开发）。'
}

function Send-Json([int]$Port, [string]$Json, [int]$TimeoutSec = 15) {
    $body = [Text.Encoding]::UTF8.GetBytes($Json)
    return Invoke-RestMethod -Uri "http://127.0.0.1:$Port/" -Method POST `
        -ContentType 'application/json; charset=utf-8' -Body $body -TimeoutSec $TimeoutSec
}

function Test-PortAlive([int]$Port) {
    try {
        $resp = Send-Json $Port '{"action":"ping"}' 3
        return [bool]$resp.success
    } catch {
        return $false
    }
}

Write-Host '============================================' -ForegroundColor Yellow
Write-Host ' CAXA plugin hot reload (caxa_loader + slot)' -ForegroundColor Yellow
Write-Host '============================================' -ForegroundColor Yellow

# ---------- 1) 编译 ----------
if (-not $SkipBuild) {
    $msbuild = Find-Msbuild
    Write-Step "MSBuild mycaxa ($Config x64)"
    Write-Host "使用 MSBuild: $msbuild"
    & $msbuild $vcxproj /p:Configuration=$Config /p:Platform=x64 /t:Build /v:minimal /m
    if ($LASTEXITCODE -ne 0) { throw 'mycaxa 编译失败' }
}

if (-not (Test-Path -LiteralPath $crxPath)) {
    throw "未找到编译输出: $crxPath"
}

# 壳不存在时编译一次（CAXA 中已加载的旧壳不受影响；新壳需重启 CAXA 后 CRXLOAD 一次）
if (-not (Test-Path -LiteralPath $loaderCrxPath)) {
    Write-Step "MSBuild caxa_loader (首次构建壳)"
    $msbuild = Find-Msbuild
    & $msbuild $loaderVcxproj /p:Configuration=$Config /p:Platform=x64 /t:Build /v:minimal /m
    if ($LASTEXITCODE -ne 0) { throw 'caxa_loader 编译失败' }
}

# ---------- 2) 部署 core 槽 ----------
Write-Step "部署 core 槽 -> $coreRoot"
$slotId = Get-Date -Format 'yyyyMMddHHmmssfff'
$slotDir = Join-Path $coreRoot $slotId
New-Item -ItemType Directory -Path $slotDir -Force | Out-Null
Copy-Item -LiteralPath $crxPath -Destination (Join-Path $slotDir 'mycaxa.crx') -Force

Set-Content -LiteralPath (Join-Path $coreRoot 'active.txt') -Value $slotId -Encoding UTF8
Write-Host "Deployed slot $slotId -> $slotDir\mycaxa.crx" -ForegroundColor Green

# Slot GC：保留最近 5 个 + active
$activeId = (Get-Content -LiteralPath (Join-Path $coreRoot 'active.txt') -Raw).Trim()
$allSlots = Get-ChildItem -LiteralPath $coreRoot -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending
$keep = @($allSlots | Select-Object -First 5 | ForEach-Object { $_.Name }) + @($activeId)
$pruned = 0
foreach ($d in $allSlots) {
    if ($d.Name -in $keep) { continue }
    try {
        Remove-Item -LiteralPath $d.FullName -Recurse -Force -ErrorAction Stop
        $pruned++
    } catch {
        # CAXA 进程可能仍持有 crx 句柄 → 跳过，下轮再试
    }
}
if ($pruned -gt 0) {
    Write-Host ("Pruned {0} old slot(s)" -f $pruned) -ForegroundColor DarkGray
}

if ($BuildOnly) {
    Write-Host ''
    Write-Host 'BuildOnly：槽已部署。' -ForegroundColor Green
    Write-Host "手动触发: POST $LoaderPort {'action':'reload'}，或写 reload.request 到 $coreRoot" -ForegroundColor DarkGray
    exit 0
}

# ---------- 3) 触发热重载（先 HTTP，失败再写 reload.request 兜底，避免双重触发） ----------
Write-Step "通过 caxa_loader 桥 ($LoaderPort) 触发 reload"
if (Test-PortAlive $LoaderPort) {
    try {
        $resp = Send-Json $LoaderPort '{"action":"reload"}' 30
        Write-Host ("reload: " + $resp.message) -ForegroundColor Yellow
    } catch {
        Write-Warning "reload 请求失败: $($_.Exception.Message)"
        Set-Content -LiteralPath (Join-Path $coreRoot 'reload.request') -Value (Get-Date -Format 'O') -Encoding UTF8
        Write-Warning '已写入 reload.request，caxa_loader 会自行拾取。'
    }
} else {
    Write-Warning "caxa_loader 桥不可用（端口 $LoaderPort）。"
    Set-Content -LiteralPath (Join-Path $coreRoot 'reload.request') -Value (Get-Date -Format 'O') -Encoding UTF8
    Write-Warning '已写入 reload.request 兜底。若 CAXA 中尚未加载壳：'
    Write-Warning "  请先在 CAXA 命令行一次性执行: CRXLOAD 选择 $loaderCrxPath"
    Write-Warning '  然后重新运行本脚本（-SkipBuild）即可自动热重载。'
}

# ---------- 4) 等待 mycaxa 桥恢复 ----------
Write-Step "等待 mycaxa 命令桥 ($MycaxaPort) 恢复"
$deadline = (Get-Date).AddSeconds($WaitTimeoutSec)
$up = $false
while ((Get-Date) -lt $deadline) {
    if (Test-PortAlive $MycaxaPort) { $up = $true; break }
    Start-Sleep -Milliseconds 800
}

if ($up) {
    Write-Host 'mycaxa 已重新加载，命令桥恢复。' -ForegroundColor Green
    try {
        $info = Send-Json $MycaxaPort '{"action":"plugin_info"}' 10
        Write-Host ("plugin_info: " + $info.message) -ForegroundColor Cyan
    } catch { }
    exit 0
}

Write-Warning "超时：mycaxa 桥未恢复。请查看 CAXA 命令行输出（可能 CRXLOAD 失败或编译配置不匹配）。"
exit 1
