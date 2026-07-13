Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipPath = "E:\code\code\distribution\工作项目助手_v20260710_180343.zip"
$zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)

# Check for any dist-electron related entries with either slash style
$entries = $zip.Entries | Where-Object { 
    $_.FullName -like "*dist-electron*" -or $_.FullName -like "*electron_app*"
} | Select-Object -First 20

Write-Host "First 20 electron_app related entries:"
$entries | ForEach-Object { Write-Host $_.FullName }

$zip.Dispose()
