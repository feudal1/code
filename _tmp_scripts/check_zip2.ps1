Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipPath = "E:\code\code\distribution\工作项目助手_v20260710_175736.zip"
$zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)

# Find entries matching dist-electron
$entries = $zip.Entries | Where-Object { $_.FullName -like "package/electron_app/dist-electron/*" }
Write-Host "dist-electron entries in zip:"
$entries | ForEach-Object { Write-Host $_.FullName }

$zip.Dispose()
