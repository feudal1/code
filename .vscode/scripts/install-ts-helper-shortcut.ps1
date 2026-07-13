$ErrorActionPreference = 'Stop'

try { [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false) } catch {}

# 自动探测脚本位置:脚本本体跟 start-ts-helper.ps1 都在同目录(.vscode\scripts\)
# 这样不依赖 Z: 路径层级,也不依赖共享盘根结构是否含 \code\code。
$scriptDir  = Split-Path -Parent $MyInvocation.MyCommand.Definition
$ps1        = Join-Path $scriptDir 'start-ts-helper.ps1'
if (-not (Test-Path $ps1)) {
    Write-Host "[X] 找不到启动脚本: $ps1" -ForegroundColor Red
    Write-Host "    请确认 start-ts-helper.ps1 与本脚本在同一目录" -ForegroundColor Yellow
    exit 1
}

# 桌面路径(优先用桌面真实路径,fallback 到公共桌面 / 当前用户桌面)
function Resolve-Desktop {
    $candidates = @(
        [Environment]::GetFolderPath('Desktop'),
        "$env:USERPROFILE\Desktop",
        "$env:PUBLIC\Desktop"
    )
    foreach ($c in $candidates) {
        if ($c -and (Test-Path $c)) { return $c }
    }
    # 兜底:用户桌面
    return "$env:USERPROFILE\Desktop"
}

$desktop = Resolve-Desktop
$lnkPath = Join-Path $desktop 'TS助手(VS助手).lnk'

# 图标:用 Windows 自带 powershell.exe 的图标(系统自带,一定能找到)
$iconFile = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"

# 工作目录:设成桌面(相对路径展开需要),运行目录不重要因为脚本内部 Set-Location
$workDir  = $desktop

# ---- 用 COM 创建快捷方式 ----
$shell    = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($lnkPath)

# cmd.exe /c 套一层,确保窗口不会因为 powershell 错误而秒关
# 末尾 pause 让窗口留到最后一行输出
$cmdArgs = 'start "TS helper" /wait powershell -NoExit -NoProfile -ExecutionPolicy Bypass -File "' + $ps1 + '"'
$shortcut.TargetPath       = 'cmd.exe'
$shortcut.Arguments        = "/c $cmdArgs & pause"
$shortcut.WorkingDirectory = $workDir
$shortcut.IconLocation     = "$iconFile,0"
$shortcut.WindowStyle      = 1   # 1 = 正常窗口
$shortcut.Description      = 'Start the VM-side TS helper (z: check, junction, deps, then dev:desktop)'
$shortcut.Save()

# ---- 顺手也放一个到开始菜单(可选,但有用) ----
$startMenu = "$env:APPDATA\Microsoft\Windows\Start Menu\Programs"
if (Test-Path $startMenu) {
    $startLnk = Join-Path $startMenu 'TS助手(VS助手).lnk'
    Copy-Item -Force $lnkPath $startLnk
}

# ---- 验证 ----
if (Test-Path $lnkPath) {
    Write-Host ""
    Write-Host "[OK] Desktop shortcut created:" -ForegroundColor Green
    Write-Host ("     " + $lnkPath) -ForegroundColor Cyan
    Write-Host ""
    Write-Host "First run: right-click the shortcut -> Run as administrator (junction step needs admin)." -ForegroundColor Yellow
    Write-Host "After that, double-click is enough. Ctrl+C stops dev:desktop." -ForegroundColor Yellow
} else {
    Write-Host "[X] 创建失败" -ForegroundColor Red
    exit 1
}