# register-cad-plugin.ps1 - 注册 AutoCAD 插件壳（cad_loader.dll）到 HKLM AutoCAD 注册表
# 非交互版：供 TS 应用「注册插件」按钮调用；自动提权（UAC），无需在窗口里按键。
# 与 csharp_cad\cad_plugin\register.ps1 逻辑一致（去掉 Read-Host / 彩色提示）。

param()

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

function Test-Admin {
    return ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# ---------- 自动提权（UAC）：父进程重新以管理员身份运行本脚本 ----------
if ($env:DSH_CAD_REG_ELEVATED -ne '1' -and -not (Test-Admin)) {
    Write-Host '需要管理员权限，正在请求 UAC…' -ForegroundColor Yellow
    $path = $PSCommandPath.Replace("'", "''")
    $proc = Start-Process -FilePath 'powershell.exe' -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass',
        '-Command', "& { `$env:DSH_CAD_REG_ELEVATED='1'; & '$path' }"
    ) -Verb RunAs -PassThru -Wait
    if ($null -eq $proc) {
        Write-Host '[FAIL] UAC 被拒绝，注册需要管理员权限。' -ForegroundColor Red
        exit 1
    }
    exit $proc.ExitCode
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$dllPath = Join-Path $repoRoot 'csharp_cad\cad_plugin\bin\Debug\net48\cad_loader.dll'

if (-not (Test-Path -LiteralPath $dllPath)) {
    Write-Host "[FAIL] 未找到 Loader DLL: $dllPath" -ForegroundColor Red
    Write-Host '请先编译 cad_plugin（「编译插件」按钮）。' -ForegroundColor Yellow
    exit 1
}

$baseKey = 'HKLM:\SOFTWARE\Autodesk\AutoCAD'
$versions = @()

if (Test-Path $baseKey) {
    Get-ChildItem $baseKey | ForEach-Object {
        $versionName = $_.PSChildName
        $versionPath = $_.PSPath
        Get-ChildItem $versionPath | ForEach-Object {
            if ($_.PSChildName -like 'ACAD-*') {
                $versions += @{ Version = $versionName; Product = $_.PSChildName; Path = (Join-Path $versionPath $_.PSChildName) }
                Write-Host "发现版本: $versionName - $($_.PSChildName)" -ForegroundColor White
            }
        }
    }
}

if ($versions.Count -eq 0) {
    Write-Host '[WARN] 未找到 AutoCAD 安装，跳过注册。' -ForegroundColor Yellow
    exit 1
}

Write-Host "找到 $($versions.Count) 个 AutoCAD 版本" -ForegroundColor Green

foreach ($v in $versions) {
    $appPath = Join-Path $v.Path 'Applications\mycad'
    Write-Host "注册: $($v.Version) - $($v.Product)" -ForegroundColor Cyan

    New-Item -Path $appPath -Force | Out-Null
    New-ItemProperty -Path $appPath -Name 'DESCRIPTION' -Value 'CAD Plugin Loader (hot-reload host)' -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $appPath -Name 'LOADCTRLS' -Value 2 -PropertyType DWord -Force | Out-Null
    New-ItemProperty -Path $appPath -Name 'LOADER' -Value $dllPath -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $appPath -Name 'MANAGED' -Value 1 -PropertyType DWord -Force | Out-Null

    Write-Host "  注册表路径: $appPath" -ForegroundColor Gray
}

Write-Host ''
Write-Host '[OK] CAD 插件注册完成。重启 AutoCAD 生效。' -ForegroundColor Green
exit 0
