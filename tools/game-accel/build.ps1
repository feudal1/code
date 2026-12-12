# 把 src/GakumasAccel.utf8.txt 转成 cmd 能正确解析的 bat（GBK + CRLF）
# 不要直接手改 GakumasAccel.bat，改 src 里的源码再跑本脚本
$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcPath = Join-Path $dir 'src\GakumasAccel.utf8.txt'
$outPath = Join-Path $dir 'GakumasAccel.bat'

$text = [IO.File]::ReadAllText($srcPath, [Text.Encoding]::UTF8)
$text = ($text -replace "`r`n", "`n") -replace "`n", "`r`n"
[IO.File]::WriteAllBytes($outPath, [Text.Encoding]::GetEncoding(936).GetBytes($text))
Write-Host "已生成 $outPath"
