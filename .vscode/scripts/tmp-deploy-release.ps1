$ErrorActionPreference = 'Stop'
Set-Location 'C:\code\code\csharp_sw\sw_plugin'
Write-Host '==> dotnet build -c Release'
dotnet build sw_plugin.csproj -c Release 2>&1 | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'Release build failed' }
$coreRoot = 'C:\code\code\csharp_sw\sw_plugin\bin\Release\net48\core'
$srcDll = Join-Path $coreRoot 'sw_plugin.dll'
Write-Host ("root sw_plugin.dll LastWriteTime: " + (Get-Item $srcDll).LastWriteTime)
$slotId = Get-Date -Format 'yyyyMMddHHmmssfff'
$slotDir = Join-Path $coreRoot $slotId
New-Item -ItemType Directory -Path $slotDir -Force | Out-Null
Get-ChildItem -LiteralPath $coreRoot -File | ForEach-Object {
    if ($_.Name -in @('active.txt', 'reload.request', 'sw_plugin.dll', 'sw_plugin.pdb')) { return }
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $slotDir $_.Name) -Force
}
Copy-Item -LiteralPath $srcDll -Destination (Join-Path $slotDir 'sw_plugin.dll') -Force
if (Test-Path (Join-Path $coreRoot 'sw_plugin.pdb')) { Copy-Item (Join-Path $coreRoot 'sw_plugin.pdb') (Join-Path $slotDir 'sw_plugin.pdb') -Force }
if (Test-Path (Join-Path $coreRoot 'x64\SQLite.Interop.dll')) { Copy-Item (Join-Path $coreRoot 'x64\SQLite.Interop.dll') (Join-Path $slotDir 'SQLite.Interop.dll') -Force }
Set-Content -LiteralPath (Join-Path $coreRoot 'active.txt') -Value $slotId -Encoding UTF8
Set-Content -LiteralPath (Join-Path $coreRoot 'reload.request') -Value (Get-Date -Format 'O') -Encoding UTF8
Write-Host "Deployed Release slot $slotId (from core root build)"
