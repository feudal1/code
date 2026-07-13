$ErrorActionPreference = 'Stop'
try {
    [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
    [Console]::InputEncoding  = [System.Text.UTF8Encoding]::new($false)
    Write-Host ('PowerShell 连接成功')
    Write-Host ('版本: ' + $PSVersionTable.PSVersion.ToString())
    Write-Host ('OS:   ' + [System.Environment]::OSVersion.VersionString)
    Write-Host ('用户: ' + $env:USERNAME)
    Write-Host ('CWD:  ' + (Get-Location).Path)
    Write-Host ('文化: ' + [System.Globalization.CultureInfo]::CurrentCulture.Name)
} catch {
    Write-Host ('ERROR: ' + $_.Exception.Message)
    exit 2
}