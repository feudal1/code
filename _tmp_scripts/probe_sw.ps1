$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

# 找所有 SLDWORKS 进程
$procs = Get-Process SLDWORKS -ErrorAction SilentlyContinue
if (-not $procs) { $procs = Get-Process | Where-Object { $_.ProcessName -like '*SLDWORKS*' } }

if (-not $procs) {
    Write-Host '[X] SLDWORKS process not found'
} else {
    Write-Host ('[OK] Found ' + $procs.Count + ' SLDWORKS process(es)')
    foreach ($p in $procs) {
        Write-Host ('  PID=' + $p.Id + '  Name=' + $p.ProcessName + '  Start=' + $p.StartTime.ToString('o'))
        Write-Host ('    Title=' + $p.MainWindowTitle + '  HWND=' + $p.MainWindowHandle)
    }
}

Write-Host '---'
$conn = Get-NetTCPConnection -LocalPort 8789 -State Listen -ErrorAction SilentlyContinue
if ($conn) {
    foreach ($c in $conn) {
        Write-Host ('Listener PID=' + $c.OwningProcess + ' Local=' + $c.LocalAddress + ':' + $c.LocalPort)
    }
} else {
    Write-Host '[!] No LISTEN on 8789'
}