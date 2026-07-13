$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

$packageDir = "E:\code\code\distribution\package"
$distDir = "E:\code\code\distribution"
$version = Get-Date -Format "yyyyMMdd_HHmmss"
$packageName = "工作项目助手_v" + $version
$zipPath = Join-Path $distDir ($packageName + ".zip")

if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($packageDir, $zipPath)

$size = [math]::Round((Get-Item $zipPath).Length / 1MB, 2)
Write-Host "Done: $zipPath"
Write-Host ("Size: $size MB")
Write-Host ""
Write-Host "dist-electron content in zip:"
Expand-Archive -Path $zipPath -DestinationPath "$env:TEMP\zip_check" -Force
Get-ChildItem "$env:TEMP\zip_check\package\electron_app\dist-electron"
Remove-Item "$env:TEMP\zip_check" -Recurse -Force
