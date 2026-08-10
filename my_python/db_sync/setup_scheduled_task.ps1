# ============================================================
# 旧版 Windows 定时任务已废弃：不再每天 17:30 访问远程数据库。
# 需要清理旧任务时运行：powershell -File setup_scheduled_task.ps1 -Remove
# ============================================================

param(
    [switch]$Remove   # 移除已注册的定时任务
)

$TaskName = "DB-Sync-InfinityFree"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$PythonExe = (Get-Command python).Source
$SyncScript = Join-Path $ScriptDir "sync_db.py"
$LogDir = "E:\my_data\db_sync_logs"

if ($Remove) {
    Write-Host "移除定时任务: $TaskName ..."
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
    Write-Host "✓ 已移除"
    exit 0
}

Write-Host "已停用旧版 DB-Sync-InfinityFree 定时任务注册。" -ForegroundColor Yellow
Write-Host "服务器/客户端均不应通过此脚本访问远程数据库；客户端应通过工作项目助手服务器 API 读取本地库。"
exit 0

# 确保日志目录存在
if (-not (Test-Path $LogDir)) {
    New-Item -ItemType Directory -Path $LogDir -Force | Out-Null
}

# 构建执行命令
$Action = New-ScheduledTaskAction -Execute $PythonExe `
    -Argument "`"$SyncScript`" pull" `
    -WorkingDirectory $ScriptDir

# 触发器：每天 17:30
$Trigger = New-ScheduledTaskTrigger -Daily -At "17:30"

# 设置（不唤醒、不强制、允许按需运行）
$Settings = New-ScheduledTaskSettingsSet `
    -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries `
    -StartWhenAvailable `
    -RunOnlyIfNetworkAvailable `
    -MultipleInstances IgnoreNew `
    -ExecutionTimeLimit (New-TimeSpan -Minutes 30)

# 用户身份
$Principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" `
    -LogonType Interactive `
    -RunLevel Highest

# 注册任务
Write-Host "注册定时任务: $TaskName"
Write-Host "  脚本:    $SyncScript"
Write-Host "  时间:    每天 17:30"
Write-Host "  日志:    $LogDir"
Write-Host ""

try {
    # 先尝试移除旧任务
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue

    Register-ScheduledTask -TaskName $TaskName `
        -Action $Action `
        -Trigger $Trigger `
        -Settings $Settings `
        -Principal $Principal `
        -Description "每天 17:30 从 InfinityFree MySQL 同步数据库到本地 SQLite" `
        -Force

    Write-Host "✓ 定时任务已注册成功！"
    Write-Host ""
    Write-Host "验证方式:"
    Write-Host "  1. 打开'任务计划程序' (taskschd.msc)"
    Write-Host "  2. 找到任务 '$TaskName'"
    Write-Host "  3. 右键 → 运行 来手动测试"
    Write-Host ""
    Write-Host "手动执行同步:"
    Write-Host "  python `"$SyncScript`" pull"
    Write-Host ""
    Write-Host "首次上传数据:"
    Write-Host "  python `"$SyncScript`" push"
} catch {
    Write-Host "✗ 注册失败: $_" -ForegroundColor Red
    Write-Host ""
    Write-Host "请以管理员身份运行 PowerShell 后重试。"
}
