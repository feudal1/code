# 在宿主机上跑：列出 SW 桥端口与地址
# 用法：powershell -NoProfile -ExecutionPolicy Bypass -File host_bridge_probe.ps1
$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

Write-Host '=== SLDWORKS processes ==='
$sw = Get-Process SLDWORKS -ErrorAction SilentlyContinue
if (-not $sw) { $sw = Get-Process | Where-Object { $_.ProcessName -like '*SLDWORKS*' } }
if (-not $sw) { Write-Host '(none)' } else {
    foreach ($p in $sw) {
        Write-Host ('  PID=' + $p.Id + '  Started=' + $p.StartTime.ToString('o') + '  Title=' + $p.MainWindowTitle)
    }
}

Write-Host ''
Write-Host '=== Listening 8780-8800 ==='
Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue |
    Where-Object { $_.LocalPort -ge 8780 -and $_.LocalPort -le 8800 } |
    Sort-Object LocalPort |
    ForEach-Object { Write-Host ('  ' + $_.LocalAddress + ':' + $_.LocalPort + '  PID=' + $_.OwningProcess) }

Write-Host ''
Write-Host '=== Adapter IPv4 ==='
Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
    Where-Object { $_.IPAddress -notmatch '^127\.' -and $_.IPAddress -ne '0.0.0.0' } |
    ForEach-Object { Write-Host ('  ' + $_.InterfaceAlias + '  ' + $_.IPAddress) }

Write-Host ''
Write-Host '=== Try these URLs from the other machine ==='
Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
    Where-Object { $_.IPAddress -notmatch '^127\.' -and $_.IPAddress -ne '0.0.0.0' } |
    ForEach-Object {
        Write-Host ('  http://' + $_.IPAddress + ':8789  (most likely SW bridge port)')
    }