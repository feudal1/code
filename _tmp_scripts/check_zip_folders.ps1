Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipPath = "E:\code\code\distribution\工作项目助手_v20260710_180532.zip"
$zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)

# Show all directories in zip
$dirs = $zip.Entries | Where-Object { $_.FullName.EndsWith('\') -or $_.FullName.EndsWith('/') } | Select-Object -First 20
$dirs | ForEach-Object { Write-Host $_.FullName }

$zip.Dispose()
