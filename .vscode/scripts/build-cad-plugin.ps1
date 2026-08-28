# Build full cad.sln (cad_contracts + cad_plugin + cad_loader) so loader/contracts
# changes also land in bin\Debug\net48 (not just the core slot).
# If bin\Debug\net48 outputs are locked by a running AutoCAD, fall back to a
# core-only build (keeps hot reload working) and warn that loader/contracts
# changes require closing AutoCAD and re-running this task.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'use-dotnet-sdk.ps1')

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$sln = Join-Path $repoRoot 'csharp_cad\cad.sln'
$coreProj = Join-Path $repoRoot 'csharp_cad\cad_plugin\cad_plugin.csproj'

function Write-Step([string]$text) {
    Write-Host ''
    Write-Host "==> $text" -ForegroundColor Cyan
}

function Test-LockOnlyFailure([string]$buildText) {
    # 仅因输出文件被占用（MSB3021/MSB3026/MSB3027）而失败，且没有编译错误（error CS*）
    return ($buildText -match 'error MSB3021|error MSB3026|error MSB3027') -and
        ($buildText -notmatch 'error CS\d+')
}

Write-Step 'dotnet build cad.sln (cad_contracts + cad_plugin + cad_loader)'
$output = dotnet build $sln -c Debug 2>&1
$output | Out-Host
$text = $output | Out-String
if ($LASTEXITCODE -eq 0) {
    exit 0
}

if (-not (Test-LockOnlyFailure $text)) {
    throw "cad.sln 构建失败（exit code $LASTEXITCODE），请查看上方错误。"
}

Write-Warning ''
Write-Warning 'bin\Debug\net48 输出被占用（通常是 AutoCAD 正在运行），cad_loader / cad_contracts 无法更新。'
Write-Warning '回退：仅编译 cad_plugin 核心（供热重载），壳/契约变更本次不生效。'
Write-Step 'dotnet build cad_plugin (core only fallback)'
$output2 = dotnet build $coreProj -c Debug 2>&1
$output2 | Out-Host
if ($LASTEXITCODE -ne 0) {
    throw '核心（cad_plugin）回退构建失败，请查看上方错误。'
}

Write-Warning ''
Write-Warning '提示：若本次改动了 cad_loader / cad_contracts，请完全退出 AutoCAD 后重新运行本任务（完整构建），再启动 AutoCAD。'
exit 0
