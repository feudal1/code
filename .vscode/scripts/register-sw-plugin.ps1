# register-sw-plugin.ps1 - 注册 SolidWorks LOADER 壳（sw_plugin_loader.dll，RegAsm /codebase）
# 非交互版：供 TS 应用「注册插件」按钮调用；自动提权（UAC），无需在窗口里按键。
# 与 csharp_sw\sw_plugin_loader\register_addin.ps1 逻辑一致（去掉 Wait-ForKey）。

param()

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

function Test-Admin {
    return ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# ---------- 自动提权（UAC）：父进程重新以管理员身份运行本脚本 ----------
if ($env:DSH_SW_REG_ELEVATED -ne '1' -and -not (Test-Admin)) {
    Write-Host '需要管理员权限，正在请求 UAC…' -ForegroundColor Yellow
    $path = $PSCommandPath.Replace("'", "''")
    $proc = Start-Process -FilePath 'powershell.exe' -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass',
        '-Command', "& { `$env:DSH_SW_REG_ELEVATED='1'; & '$path' }"
    ) -Verb RunAs -PassThru -Wait
    if ($null -eq $proc) {
        Write-Host '[FAIL] UAC 被拒绝，注册需要管理员权限。' -ForegroundColor Red
        exit 1
    }
    exit $proc.ExitCode
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$loaderProj = Join-Path $repoRoot 'csharp_sw\sw_plugin_loader\sw_plugin_loader.csproj'
$dllPath = Join-Path $repoRoot 'csharp_sw\sw_plugin\bin\Debug\net48\sw_plugin_loader.dll'

if (-not (Test-Path -LiteralPath $loaderProj)) {
    Write-Host "[FAIL] 未找到 Loader 项目: $loaderProj" -ForegroundColor Red
    exit 1
}

# Always rebuild the loader before registration.  A stale DLL can exist and
# silently pass an existence-only check, which leaves the registry pointing at
# an old loader after the loader source has changed.
Write-Host '正在重新编译 Loader...' -ForegroundColor Cyan
dotnet build $loaderProj -c Debug 2>&1 | Out-Host
if ($LASTEXITCODE -ne 0) {
    Write-Host "[FAIL] Loader 编译失败（exit $LASTEXITCODE）。请关闭 SolidWorks 后重试。" -ForegroundColor Red
    exit $LASTEXITCODE
}

if (-not (Test-Path -LiteralPath $dllPath)) {
    Write-Host "[FAIL] 编译后仍未找到 Loader DLL: $dllPath" -ForegroundColor Red
    exit 1
}

# 旧版直连注册提示：若曾用 core\sw_plugin.dll 直连，需先反注册旧项
$legacyDll = Join-Path $repoRoot 'csharp_sw\sw_plugin_loader\core\sw_plugin.dll'
if (Test-Path -LiteralPath $legacyDll) {
    Write-Host '提示：若之前直接注册过 core\sw_plugin.dll，可执行:' -ForegroundColor Yellow
    Write-Host "  RegAsm.exe `"$legacyDll`" /unregister" -ForegroundColor Gray
}

$regasm64 = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe'
$regasm = if (Test-Path -LiteralPath $regasm64) { $regasm64 } else { Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\RegAsm.exe' }

Write-Host "RegAsm: $regasm" -ForegroundColor White
Write-Host "DLL: $dllPath" -ForegroundColor White
Write-Host ''

& $regasm $dllPath /codebase
if ($LASTEXITCODE -ne 0) {
    Write-Host "[FAIL] RegAsm 注册失败（exit $LASTEXITCODE）。" -ForegroundColor Red
    exit 1
}

Write-Host ''
Write-Host '[OK] SW Loader 注册完成。重启 SolidWorks 一次后，可用热重载脚本更新业务插件。' -ForegroundColor Green
exit 0
