Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipPath = "E:\code\code\distribution\工作项目助手_v20260710_180343.zip"
$zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)

# Check for dist-electron with backslashes (Windows style)
$entries = $zip.Entries | Where-Object { $_.FullName -like "*dist-electron*" }

Write-Host "dist-electron entries:"
$entries | ForEach-Object { Write-Host $_.FullName }
Write-Host ("Total: " + $entries.Count)

$zip.Dispose()
