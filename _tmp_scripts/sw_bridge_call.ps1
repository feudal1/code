# 用法: sw_bridge_call.ps1 <action-json-or-string>
# 例:   sw_bridge_call.ps1 '{"action":"ping"}'
#      sw_bridge_call.ps1 action=ping
param(
    [Parameter(Position=0,Mandatory=$true)][string]$Body,
    [string]$Uri = 'http://127.0.0.1:8789',
    [string]$ClientName = 'cursor-powershell',
    [string]$ClientBridgeUrl = $env:SW_PLUGIN_BRIDGE_PUBLIC_URL
)
$ErrorActionPreference = 'Stop'
chcp 65001 | Out-Null
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$OutputEncoding           = [Console]::OutputEncoding

# 允许简短形式 "action=ping,key=val"
if ($Body -notmatch '^\s*\{') {
    $pairs = $Body.Split(',') | ForEach-Object {
        $k,$v = $_.Split('=',2)
        '"{0}":"{1}"' -f $k.Trim(), $v.Trim()
    }
    $Body = '{' + ($pairs -join ',') + '}'
}

$payload = $Body | ConvertFrom-Json
if ($null -eq $payload.PSObject.Properties['clientName']) {
    $payload | Add-Member -NotePropertyName clientName -NotePropertyValue $ClientName
}
if ($null -eq $payload.PSObject.Properties['clientMachineName']) {
    $payload | Add-Member -NotePropertyName clientMachineName -NotePropertyValue $env:COMPUTERNAME
}
if ($null -eq $payload.PSObject.Properties['clientUserName']) {
    $payload | Add-Member -NotePropertyName clientUserName -NotePropertyValue $env:USERNAME
}
if ($ClientBridgeUrl -and $null -eq $payload.PSObject.Properties['clientBridgeUrl']) {
    $payload | Add-Member -NotePropertyName clientBridgeUrl -NotePropertyValue $ClientBridgeUrl
}
$Body = $payload | ConvertTo-Json -Depth 40 -Compress

$bytes  = [Text.Encoding]::UTF8.GetBytes($Body)
$resp   = Invoke-RestMethod -Uri $Uri -Method POST `
            -ContentType 'application/json; charset=utf-8' -Body $bytes
$resp | ConvertTo-Json -Depth 40