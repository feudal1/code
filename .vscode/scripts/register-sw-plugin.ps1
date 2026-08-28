# register-sw-plugin.ps1
# 「注册插件」按钮：编译仓库最新 Loader+业务 core → 清掉旧 CodeBase（备份包等）→
# RegAsm 指向仓库 DLL → 启动或重启 SolidWorks，使内存中加载的就是最新槽。
# 注册表写入需 UAC；启动 SW 在未提权的父进程里做，避免 SW 以管理员身份运行。

param(
    [switch]$Elevated,
    [string]$LogFile
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'use-dotnet-sdk.ps1')
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

$LoaderGuid = 'D9C5D3A4-3B9F-4ACF-BC19-6D77D39C47CD'
$ClsidInproc = "SOFTWARE\Classes\CLSID\{$LoaderGuid}\InprocServer32"

function Test-Admin {
    return ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-NormalizedPath([string]$value) {
    if ([string]::IsNullOrWhiteSpace($value)) { return '' }
    $p = $value.Trim()
    try {
        if ($p -match '^(?i)file:') { $p = ([Uri]$p).LocalPath }
        return [IO.Path]::GetFullPath($p).TrimEnd('\', '/').ToLowerInvariant()
    } catch {
        return $p.ToLowerInvariant()
    }
}

function Get-LoaderCodeBasePath {
    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($ClsidInproc)
    if ($null -eq $key) { return $null }
    try {
        $cb = [string]$key.GetValue('CodeBase')
        if ([string]::IsNullOrWhiteSpace($cb)) { return $null }
        if ($cb -match '^(?i)file:') { return ([Uri]$cb).LocalPath }
        return $cb
    } catch {
        return $null
    } finally {
        $key.Close()
    }
}

function Set-LoaderCodeBase([string]$dllPath) {
    $uri = ([Uri]$dllPath).AbsoluteUri
    $base = "HKLM:\SOFTWARE\Classes\CLSID\{$LoaderGuid}\InprocServer32"
    if (-not (Test-Path -LiteralPath $base)) {
        throw "RegAsm 后未找到 $base"
    }
    Set-ItemProperty -LiteralPath $base -Name 'CodeBase' -Value $uri
    Get-ChildItem -LiteralPath $base -ErrorAction SilentlyContinue | ForEach-Object {
        $props = Get-ItemProperty -LiteralPath $_.PSPath -ErrorAction SilentlyContinue
        if ($null -ne $props.CodeBase) {
            Set-ItemProperty -LiteralPath $_.PSPath -Name 'CodeBase' -Value $uri
        }
    }
}

function Invoke-RegAsm([string]$regasm, [string]$dll, [string[]]$extraArgs) {
    if (-not (Test-Path -LiteralPath $dll)) {
        Write-Host "      跳过（文件不存在）: $dll" -ForegroundColor DarkGray
        return 0
    }
    $regArgs = @($dll) + @($extraArgs)
    # 2>&1 会把 RegAsm 的 stderr 警告包装成 ErrorRecord；脚本是 Stop，会把
    # RA0000（unsigned /codebase，预期警告）当成终止错误。调用期间改为 Continue。
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & $regasm @regArgs 2>&1
        $exit = 0
        if ($null -ne $LASTEXITCODE) { $exit = [int]$LASTEXITCODE }
    } finally {
        $ErrorActionPreference = $prevEap
    }
    $lines = foreach ($item in @($output)) {
        if ($item -is [System.Management.Automation.ErrorRecord]) { $item.ToString() }
        else { [string]$item }
    }
    $text = ($lines -join [Environment]::NewLine)
    if ($text.Trim()) { Write-Host $text }
    if ($exit -ne 0 -and $text -match '(?i)successfully') { $exit = 0 }
    return $exit
}

function Invoke-RegisterLatest {
    $repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
    $loaderProj = Join-Path $repoRoot 'csharp_sw\sw_plugin_loader\sw_plugin_loader.csproj'
    $dllPath = Join-Path $repoRoot 'csharp_sw\sw_plugin\bin\Debug\net48\sw_plugin_loader.dll'

    if (-not (Test-Path -LiteralPath $loaderProj)) {
        throw "未找到 Loader 项目: $loaderProj"
    }

    Write-Host '正在编译最新 Loader + 业务插件…' -ForegroundColor Cyan
    $coreProj = Join-Path $repoRoot 'csharp_sw\sw_plugin\sw_plugin.csproj'
    dotnet build $coreProj -c Debug 2>&1 | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "业务插件编译失败（exit $LASTEXITCODE）。若 DLL 被占用，请先关闭 SolidWorks。"
    }
    dotnet build $loaderProj -c Debug -p:SkipBuildCoreBeforeLoader=true 2>&1 | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "Loader 编译失败（exit $LASTEXITCODE）。若 sw_plugin_loader.dll 被占用，请先关闭 SolidWorks。"
    }
    if (-not (Test-Path -LiteralPath $dllPath)) {
        throw "编译后仍未找到 Loader DLL: $dllPath"
    }

    $oldPath = Get-LoaderCodeBasePath
    Write-Host "当前 CodeBase: $(if ($oldPath) { $oldPath } else { '(无)' })" -ForegroundColor Gray
    Write-Host "目标 DLL:      $dllPath" -ForegroundColor Gray

    $regasm64 = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe'
    $regasm = if (Test-Path -LiteralPath $regasm64) { $regasm64 } else { Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\RegAsm.exe' }
    Write-Host "RegAsm: $regasm" -ForegroundColor White

    if ($oldPath -and ((Get-NormalizedPath $oldPath) -ne (Get-NormalizedPath $dllPath))) {
        Write-Host "[1/3] 反注册旧 Loader: $oldPath" -ForegroundColor Cyan
        $code = Invoke-RegAsm $regasm $oldPath @('/unregister')
        if ([int]$code -ne 0) {
            Write-Host "      [INFO] 旧路径反注册返回 $code，继续改写 CodeBase" -ForegroundColor Yellow
        } else {
            Write-Host '      [OK] 已反注册旧路径' -ForegroundColor Green
        }
    }

    Write-Host '[2/3] 反注册仓库 Loader（清残留）' -ForegroundColor Cyan
    $code = Invoke-RegAsm $regasm $dllPath @('/unregister')
    if ([int]$code -ne 0) {
        Write-Host "      [INFO] unregister skipped (exit $code)" -ForegroundColor Yellow
    }

    Write-Host '[3/3] RegAsm /codebase 注册仓库最新 Loader' -ForegroundColor Cyan
    $code = Invoke-RegAsm $regasm $dllPath @('/codebase')
    if ([int]$code -ne 0) {
        throw "RegAsm 注册失败（exit $code）"
    }

    Set-LoaderCodeBase $dllPath

    $startup = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey("SOFTWARE\SolidWorks\AddInsStartup\{$LoaderGuid}")
    $startup.SetValue($null, 1, [Microsoft.Win32.RegistryValueKind]::DWord)
    $startup.Close()

    $actual = Get-LoaderCodeBasePath
    if ((Get-NormalizedPath $actual) -ne (Get-NormalizedPath $dllPath)) {
        throw "注册后 CodeBase 仍不是仓库 DLL。`n  实际: $actual`n  期望: $dllPath"
    }

    $activeFile = Join-Path $repoRoot 'csharp_sw\sw_plugin\bin\Debug\net48\core\active.txt'
    $slot = if (Test-Path -LiteralPath $activeFile) { (Get-Content -LiteralPath $activeFile -Raw).Trim() } else { '(无 active.txt)' }
    Write-Host ''
    Write-Host "[OK] CodeBase 已指向仓库 Loader" -ForegroundColor Green
    Write-Host "     $actual" -ForegroundColor Green
    Write-Host "     业务槽: $slot" -ForegroundColor Green
}

function Test-SwBridge {
    try {
        Invoke-RestMethod -Uri 'http://127.0.0.1:8789' -Method POST `
            -ContentType 'application/json; charset=utf-8' `
            -Body ([Text.Encoding]::UTF8.GetBytes('{"action":"ping"}')) `
            -TimeoutSec 3 | Out-Null
        return $true
    } catch {
        return $false
    }
}

function Get-SwHostInfo {
    try {
        return Invoke-RestMethod -Uri 'http://127.0.0.1:8789' -Method POST `
            -ContentType 'application/json; charset=utf-8' `
            -Body ([Text.Encoding]::UTF8.GetBytes('{"action":"get_plugin_host_info"}')) `
            -TimeoutSec 8
    } catch {
        return $null
    }
}

function Test-SwUsingRepoLoader([string]$repoDll) {
    $info = Get-SwHostInfo
    if ($null -eq $info) { return $false }
    $loaded = [string]$info.PluginLoaderPath
    if ([string]::IsNullOrWhiteSpace($loaded)) { $loaded = [string]$info.pluginLoaderPath }
    if ([string]::IsNullOrWhiteSpace($loaded)) { return $false }
    return (Get-NormalizedPath $loaded) -eq (Get-NormalizedPath $repoDll)
}

function Stop-SolidWorksGracefully {
    $procs = @(Get-Process -Name SLDWORKS -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) { return $true }
    Write-Host '正在关闭 SolidWorks，以便加载新注册的 Loader…' -ForegroundColor Yellow
    foreach ($p in $procs) {
        try { $null = $p.CloseMainWindow() } catch {}
    }
    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline -and (Get-Process -Name SLDWORKS -ErrorAction SilentlyContinue)) {
        Start-Sleep -Seconds 1
    }
    if (Get-Process -Name SLDWORKS -ErrorAction SilentlyContinue) {
        Write-Host '[WARN] SolidWorks 未在 30 秒内退出（可能有未保存文档）。请保存后手动重启，才会加载新 Loader。' -ForegroundColor Yellow
        return $false
    }
    Write-Host 'SolidWorks 已退出。' -ForegroundColor Green
    return $true
}

function Start-SolidWorksAndWait {
    $launch = Join-Path $PSScriptRoot 'launch-solidworks.ps1'
    Write-Host '正在启动 SolidWorks 并加载最新插件…' -ForegroundColor Cyan
    & $launch
    if ($LASTEXITCODE -ne 0) {
        throw "启动 SolidWorks 失败（exit $LASTEXITCODE）"
    }
    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline) {
        if (Test-SwBridge) { break }
        Start-Sleep -Seconds 2
    }
    $info = Get-SwHostInfo
    if ($null -eq $info) {
        Write-Host '[WARN] SolidWorks 已启动，但 8789 桥尚未就绪。稍后再点「同步插件侧列表」确认。' -ForegroundColor Yellow
        return
    }
    $loader = [string]$info.PluginLoaderPath
    if ([string]::IsNullOrWhiteSpace($loader)) { $loader = [string]$info.pluginLoaderPath }
    $core = [string]$info.PluginCorePath
    if ([string]::IsNullOrWhiteSpace($core)) { $core = [string]$info.pluginCorePath }
    Write-Host "[OK] 已加载: loader=$loader" -ForegroundColor Green
    if ($core) { Write-Host "          core=$core" -ForegroundColor Green }
}

function Invoke-LoadLatestIntoSolidWorks {
    $repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
    $dllPath = Join-Path $repoRoot 'csharp_sw\sw_plugin\bin\Debug\net48\sw_plugin_loader.dll'
    $reload = Join-Path $PSScriptRoot 'sw-bridge-reload-plugin.ps1'
    $running = @(Get-Process -Name SLDWORKS -ErrorAction SilentlyContinue)

    if ($running.Count -eq 0) {
        Start-SolidWorksAndWait
        return
    }

    if (Test-SwUsingRepoLoader $dllPath) {
        Write-Host 'SolidWorks 已在使用仓库 Loader，热重载业务 core…' -ForegroundColor Cyan
        & $reload
        if ($LASTEXITCODE -ne 0) {
            Write-Host '[WARN] 热重载返回非零。若命令列表未更新，请再点一次 SW 里的插件菜单。' -ForegroundColor Yellow
        }
        return
    }

    Write-Host 'SolidWorks 内存中仍是旧 Loader（备份包路径），必须重启才能切到仓库最新版。' -ForegroundColor Yellow
    if (Stop-SolidWorksGracefully) {
        Start-SolidWorksAndWait
    }
}

# ---------- UAC：仅注册表/编译在提权进程；加载 SW 留在父进程 ----------
# 必须用 -File（不要 -Command & script），否则脚本里的 exit 1 不会变成进程 ExitCode，
# 父进程会误以为注册成功并继续去启动 SolidWorks。
if ($Elevated) {
    $code = 0
    if ($LogFile) {
        try { Start-Transcript -Path $LogFile -Force | Out-Null } catch {}
    }
    try {
        Invoke-RegisterLatest
    } catch {
        Write-Host "[FAIL] $($_.Exception.Message)" -ForegroundColor Red
        $code = 1
    }
    if ($LogFile) {
        try { Stop-Transcript | Out-Null } catch {}
    }
    exit $code
}

if (-not (Test-Admin)) {
    Write-Host '需要管理员权限以改写 COM 注册表，正在请求 UAC…' -ForegroundColor Yellow
    $logFile = Join-Path $env:TEMP 'dsh-sw-plugin-register.log'
    $proc = Start-Process -FilePath 'powershell.exe' -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass',
        '-File', $PSCommandPath,
        '-Elevated',
        '-LogFile', $logFile
    ) -Verb RunAs -PassThru -Wait
    if ($null -eq $proc) {
        Write-Host '[FAIL] UAC 被拒绝，注册需要管理员权限。' -ForegroundColor Red
        exit 1
    }
    if (Test-Path -LiteralPath $logFile) {
        Write-Host '---------- 提权进程输出 ----------' -ForegroundColor DarkGray
        Get-Content -LiteralPath $logFile -Encoding Unicode | Out-Host
        Write-Host '----------------------------------' -ForegroundColor DarkGray
    }
    if ($proc.ExitCode -ne 0) {
        Write-Host "[FAIL] 注册失败（exit $($proc.ExitCode)）。" -ForegroundColor Red
        exit $proc.ExitCode
    }
} else {
    try {
        Invoke-RegisterLatest
    } catch {
        Write-Host "[FAIL] $($_.Exception.Message)" -ForegroundColor Red
        exit 1
    }
}

try {
    Invoke-LoadLatestIntoSolidWorks
    Write-Host ''
    Write-Host '[OK] 注册完成，已按仓库最新 Loader/core 加载。' -ForegroundColor Green
    exit 0
} catch {
    Write-Host "[FAIL] 注册表已更新，但加载 SolidWorks 失败: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host '请手动打开 SolidWorks，或保存文档后重启。' -ForegroundColor Yellow
    exit 1
}
