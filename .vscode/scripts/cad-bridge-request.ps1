# cad-bridge-request.ps1 - 向 AutoCAD 插件命令桥（cad_loader 内, 默认 8792）发送 JSON 请求
param(
    [Parameter(Mandatory = $true)][string]$Json,
    [int]$Port = 8792,
    [int]$TimeoutSec = 20
)

$ErrorActionPreference = 'Stop'

$body = [Text.Encoding]::UTF8.GetBytes($Json)
$resp = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/" -Method POST `
    -ContentType 'application/json; charset=utf-8' -Body $body -TimeoutSec $TimeoutSec
$resp | ConvertTo-Json -Depth 6
