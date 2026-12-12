param(
  [switch]$Off,
  [int]$Port = 7890,
  [int]$AfterMinutes = 0
)
# 临时把「系统代理」(WinINET) 指向本地 Clash/代理端口，让 Edge 等浏览器的登录页也走代理。
# 只写 HKCU 的 Internet Settings 并通知系统，不动 WinHTTP、不动代理客户端本身。
$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
$backup = Join-Path $dir 'browser-proxy-backup.json'

Add-Type @'
using System;
using System.Runtime.InteropServices;
public class WinInetNotify {
  [DllImport("wininet.dll", SetLastError=true)] static extern bool InternetSetOption(IntPtr h, int o, IntPtr b, int l);
  // 39 = INTERNET_OPTION_SETTINGS_CHANGED, 37 = INTERNET_OPTION_REFRESH
  public static void Fire() { InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0); InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0); }
}
'@

if ($AfterMinutes -gt 0) { Start-Sleep -Seconds ($AfterMinutes * 60) }

if ($Off) {
  if (Test-Path $backup) {
    $b = Get-Content $backup -Raw | ConvertFrom-Json
    Set-ItemProperty $key -Name ProxyEnable -Value ([int]$b.ProxyEnable) -Type DWord
    if ($b.ProxyServer) {
      Set-ItemProperty $key -Name ProxyServer -Value ([string]$b.ProxyServer)
    } else {
      Remove-ItemProperty $key -Name ProxyServer -ErrorAction SilentlyContinue
    }
    Remove-Item $backup -Force
    [WinInetNotify]::Fire()
    Write-Output '浏览器代理已还原'
  } else {
    Write-Output '没有待还原的浏览器代理设置'
  }
  exit 0
}

# 开：先备份原来的系统代理状态（已开过就不覆盖备份，保证还原回最初的值）
$cur = Get-ItemProperty $key
if (-not (Test-Path $backup)) {
  @{ ProxyEnable = [int]$cur.ProxyEnable; ProxyServer = [string]$cur.ProxyServer } |
    ConvertTo-Json | Set-Content -Path $backup -Encoding utf8
}
Set-ItemProperty $key -Name ProxyServer -Value ('127.0.0.1:' + $Port)
Set-ItemProperty $key -Name ProxyEnable -Value 1 -Type DWord
[WinInetNotify]::Fire()
Write-Output ('浏览器代理已开启：127.0.0.1:' + $Port)
