$ErrorActionPreference = "Stop"
$zipPath = "E:\code\code\distribution\工作项目助手_v20260710_175736.zip"
$checkDir = "$env:TEMP\dist_electron_check"
if (Test-Path $checkDir) { Remove-Item $checkDir -Recurse -Force }
New-Item -ItemType Directory -Path $checkDir -Force | Out-Null
Expand-Archive -Path $zipPath -DestinationPath $checkDir -Force
Get-ChildItem "$checkDir\package\electron_app" -Directory
Get-ChildItem "$checkDir\package\electron_app\dist-electron" -ErrorAction SilentlyContinue
Write-Host "Total in zip:"
(Get-Item $zipPath).Length / 1MB
