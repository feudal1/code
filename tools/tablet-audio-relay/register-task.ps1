# 注册登录自启计划任务「tablet-audio-relay」（conhost --headless，无窗口）。
# 没手机连时进程只占端口待命。幂等，可 -Test 试跑一次。
param([switch]$Test)
$ErrorActionPreference = 'Stop'

$taskName = 'tablet-audio-relay'
$user = "$env:USERDOMAIN\$env:USERNAME"
$conhost = "$env:SystemRoot\System32\conhost.exe"
$cmd = Join-Path $PSScriptRoot 'run-tablet-audio-relay.cmd'

$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew
$action = New-ScheduledTaskAction -Execute $conhost -Argument "--headless C:\Windows\System32\cmd.exe /c `"$cmd`""

Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Settings $settings -Force | Out-Null
Write-Output "registered '$taskName'"

if ($Test) {
  Start-ScheduledTask -TaskName $taskName
  Write-Output 'test run dispatched; check 8876 / %TEMP%\tablet-audio-relay-out.log'
}