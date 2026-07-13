$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

$packageDir = "E:\code\code\distribution\package"
$distDir = "E:\code\code\distribution"
$version = Get-Date -Format "yyyyMMdd_HHmmss"
$packageName = "工作项目助手_v" + $version
$zipPath = Join-Path $distDir ($packageName + ".zip")

Write-Host "Creating: $zipPath"
Write-Host "Package dir: $packageDir"
Write-Host "Verifying dist-electron exists:"
Get-ChildItem "$packageDir\electron_app\dist-electron" | ForEach-Object { Write-Host $_.Name }

if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($packageDir, $zipPath)

$size = [math]::Round((Get-Item $zipPath).Length / 1MB, 2)
Write-Host "Done: $zipPath"
Write-Host ("Size: $size MB")

# Verify dist-electron is in the zip
$zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
$entries = $zip.Entries | Where-Object { $_.FullName -like "package/electron_app/dist-electron/*" }
Write-Host "dist-electron entries in zip:"
$entries | ForEach-Object { Write-Host ("  " + $_.Name) }
$zip.Dispose()
