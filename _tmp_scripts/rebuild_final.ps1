$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

$packageDir = "E:\code\code\distribution\package"
$distDir = "E:\code\code\distribution"
$version = Get-Date -Format "yyyyMMdd_HHmmss"
$packageName = "工作项目助手_v" + $version
$zipPath = Join-Path $distDir ($packageName + ".zip")

# Remove old zips
Get-ChildItem $distDir -Filter "*.zip" | Remove-Item -Force

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($packageDir, $zipPath)

$size = [math]::Round((Get-Item $zipPath).Length / 1MB, 2)
Write-Host "Done: $zipPath"
Write-Host ("Size: " + $size + " MB")

# Verify
$zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
$deEntries = $zip.Entries | Where-Object { $_.FullName -like "*dist-electron*" }
Write-Host "dist-electron in zip:"
$deEntries | ForEach-Object { Write-Host ("  " + $_.FullName) }
$zip.Dispose()
