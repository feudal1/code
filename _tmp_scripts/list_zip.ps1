[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

$distDir = "E:\code\code\distribution"
$files = Get-ChildItem $distDir -Filter "*.zip"
$files | ForEach-Object {
    Write-Host ("Old name: " + $_.Name)
}
