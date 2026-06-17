param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$JsonBody,
    [string]$Uri = "http://127.0.0.1:8789"
)

$ErrorActionPreference = 'Stop'

# 请求体与响应中的中文路径/零件名需 UTF-8；默认控制台编码会导致乱码
try {
    chcp 65001 | Out-Null
    [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
    $OutputEncoding = [Console]::OutputEncoding
} catch {}

$resp = Invoke-RestMethod `
    -Uri $Uri `
    -Method POST `
    -ContentType "application/json; charset=utf-8" `
    -Body ([Text.Encoding]::UTF8.GetBytes($JsonBody))

$resp | ConvertTo-Json -Depth 30
