$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

Write-Host '=== SLDWORKS processes ==='
$sw = Get-Process SLDWORKS -ErrorAction SilentlyContinue
if (-not $sw) { $sw = Get-Process | Where-Object { $_.ProcessName -like '*SLDWORKS*' } }
if (-not $sw) { Write-Host '(none)' } else {
    foreach ($p in $sw) {
        Write-Host ('  PID=' + $p.Id + '  Started=' + $p.StartTime.ToString('o') + '  Title=' + $p.MainWindowTitle + '  HWND=' + $p.MainWindowHandle)
    }
}

Write-Host ''
Write-Host '=== Listening on 8780-8800 ==='
$listen = Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue |
    Where-Object { $_.LocalPort -ge 8780 -and $_.LocalPort -le 8800 } |
    Sort-Object LocalPort
if (-not $listen) { Write-Host '(none)' } else {
    foreach ($c in $listen) {
        Write-Host ('  ' + $c.LocalAddress + ':' + $c.LocalPort + '  PID=' + $c.OwningProcess)
    }
}

Write-Host ''
Write-Host '=== Established to 8780-8800 ==='
$est = Get-NetTCPConnection -State Established -ErrorAction SilentlyContinue |
    Where-Object { $_.RemotePort -ge 8780 -and $_.RemotePort -le 8800 } |
    Sort-Object RemotePort
if (-not $est) { Write-Host '(none)' } else {
    foreach ($c in $est) {
        Write-Host ('  ' + $c.LocalAddress + ':' + $c.LocalPort + ' -> ' + $c.RemoteAddress + ':' + $c.RemotePort + '  PID=' + $c.OwningProcess)
    }
}

Write-Host ''
Write-Host '=== All listeners (any port) for SLDWORKS PIDs ==='
foreach ($p in $sw) {
    $ports = Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue |
        Where-Object { $_.OwningProcess -eq $p.Id }
    foreach ($c in $ports) {
        Write-Host ('  SLDWORKS PID=' + $p.Id + ' listens ' + $c.LocalAddress + ':' + $c.LocalPort)
    }
}