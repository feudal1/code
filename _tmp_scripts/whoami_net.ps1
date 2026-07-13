$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

Write-Host '=== 本机所有 IPv4 + MAC ==='
Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
    ForEach-Object {
        $mac = (Get-NetAdapter -InterfaceIndex $_.InterfaceIndex -ErrorAction SilentlyContinue).MacAddress
        Write-Host ('  ' + $_.IPAddress + '  on ' + $_.InterfaceAlias + '  MAC=' + $mac)
    }

Write-Host ''
Write-Host '=== ARP 表中 192.168.0.x 邻居 ==='
Get-NetNeighbor -AddressFamily IPv4 -State Reachable,Stale,Delay,Probe,Incomplete,Reachable,Persistent -ErrorAction SilentlyContinue |
    Where-Object { $_.IPAddress -like '192.168.0.*' } |
    ForEach-Object { Write-Host ('  ' + $_.IPAddress + '  MAC=' + $_.LinkLayerAddress + '  State=' + $_.State) }

Write-Host ''
Write-Host '=== 宿主机名 ping 看实际走哪 ==='
$p = New-Object System.Net.NetworkInformation.Ping
$r = $p.Send('PC-20251107PUIW', 2000)
if ($r.Status -eq 'Success') {
    Write-Host ('  ping 成功 -> ' + $r.Address + '  RTT=' + $r.RoundtripTime + 'ms')
} else {
    Write-Host ('  ping 失败: ' + $r.Status)
}

Write-Host ''
Write-Host '=== 走 192.168.0.234 (本机 IP) 的 8789 ==='
try {
    $c = New-Object System.Net.Sockets.TcpClient
    $iar = $c.BeginConnect('192.168.0.234', 8789, $null, $null)
    $ok = $iar.AsyncWaitHandle.WaitOne(2000)
    if ($ok -and $c.Connected) {
        Write-Host '  [OK] connected to 192.168.0.234:8789'
    } else {
        Write-Host '  [X ] cannot connect 192.168.0.234:8789'
    }
    $c.Close()
} catch {
    Write-Host ('  [X ] ' + $_.Exception.Message)
}