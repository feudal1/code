# register-caxa-plugin.ps1 - 注册/加载 CAXA 插件（编译 mycaxa.crx → 部署 core 槽 → 触发 caxa_loader 重载）
# CAXA 插件为 .crx，无系统注册表项；「注册」等价于让 CAXA 加载最新 mycaxa.crx：
#   1) MSBuild 编译 mycaxa.crx（Debug-VS2026 x64，壳缺失时一并编译 caxa_loader）
#   2) 拷贝到 caxa_loader 同目录 core\<slotId>\，写 active.txt
#   3) 通过 caxa_loader 桥(8798) 触发 reload；桥不可用时写 reload.request 兜底
# 首次使用需在 CAXA 命令行一次性 CRXLOAD caxa_loader.crx（脚本失败信息会提示路径）。
# 本脚本直接委托 .vscode\scripts\reload-caxa.ps1，供 TS 应用「注册插件」按钮调用。

param(
    [string]$Config = 'Debug-VS2026'
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

$reloadScript = Join-Path $PSScriptRoot 'reload-caxa.ps1'
if (-not (Test-Path -LiteralPath $reloadScript)) {
    Write-Host "[FAIL] 未找到 $reloadScript" -ForegroundColor Red
    exit 1
}

Write-Host '============================================' -ForegroundColor Yellow
Write-Host ' CAXA 插件注册（编译 + 部署 core 槽 + 重载）' -ForegroundColor Yellow
Write-Host '============================================' -ForegroundColor Yellow

& $reloadScript -Config $Config
exit $LASTEXITCODE
