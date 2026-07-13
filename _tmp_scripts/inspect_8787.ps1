$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

Write-Host '=== PID 11384 ==='
$p = Get-CimInstance Win32_Process -Filter 'ProcessId=11384' -ErrorAction SilentlyContinue
if ($p) {
    Write-Host ('  Name    : ' + $p.Name)
    Write-Host ('  Path    : ' + $p.ExecutablePath)
    Write-Host ('  CmdLine : ' + $p.CommandLine)
    Write-Host ('  Parent  : ' + $p.ParentProcessId)
    if ($p.ParentProcessId) {
        $pp = Get-CimInstance Win32_Process -Filter "ProcessId=$($p.ParentProcessId)" -ErrorAction SilentlyContinue
        if ($pp) { Write-Host ('  Parent  : ' + $pp.Name + ' (' + $pp.ExecutablePath + ')') }
    }
}

Write-Host ''
Write-Host '=== Listening sockets for 11384 ==='
Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue |
    Where-Object { $_.OwningProcess -eq 11384 } |
    ForEach-Object { Write-Host ('  ' + $_.LocalAddress + ':' + $_.LocalPort) }

Write-Host ''
Write-Host '=== Children of 11384 ==='
Get-CimInstance Win32_Process -ErrorAction SilentlyContinue |
    Where-Object { $_.ParentProcessId -eq 11384 } |
    ForEach-Object { Write-Host ('  PID=' + $_.ProcessId + '  ' + $_.Name + '  ' + $_.CommandLine) }