# register_ui.ps1 - 定位 CAXA 插件产物并打印加载方式
# CAXA .crx 没有 OS 级"注册表"概念；CAXA 启动后在命令行执行 CRXLOAD 选择 .crx 即可加载。
# 本脚本做两件事：
#   1) 校验 mycaxa.vcxproj 常见输出目录下是否存在 mycaxa.crx（Debug/Release × x64）
#   2) 若没有，给出编译命令（msbuild / b.bat）让用户先编译
# 不会写注册表；管理员权限非必需。
# 位置：my_caxa/ObjectCRX_Samples/mycaxa/register_ui.ps1

$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$mycaxaDir = $scriptDir

Write-Host '============================================' -ForegroundColor Yellow
Write-Host ' CAXA 插件加载（CRXLOAD，无 OS 级注册）' -ForegroundColor Yellow
Write-Host '============================================' -ForegroundColor Yellow
Write-Host "工程目录: $mycaxaDir"
Write-Host ''

$candidates = @(
    @{ Configuration = 'Debug';          Platform = 'x64' },
    @{ Configuration = 'Debug-VS2022';   Platform = 'x64' },
    @{ Configuration = 'Debug-VS2026';   Platform = 'x64' },
    @{ Configuration = 'Release';        Platform = 'x64' }
)

$found = $null
foreach ($c in $candidates) {
    $p = Join-Path $mycaxaDir (Join-Path $c.Platform (Join-Path $c.Configuration 'mycaxa.crx'))
    if (Test-Path -LiteralPath $p) {
        $found = $p
        Write-Host ('[OK] 找到产物: ' + $p) -ForegroundColor Green
        Write-Host ('      配置: ' + $c.Configuration + ' | ' + $c.Platform) -ForegroundColor Green
        break
    }
}

if ($null -eq $found) {
    Write-Host '[未找到] mycaxa.crx，请先编译。常用命令：' -ForegroundColor Red
    Write-Host '  cd my_caxa\ObjectCRX_Samples\mycaxa' -ForegroundColor Gray
    Write-Host '  .\b.bat                                              # 自动找 MSBuild，Debug | x64' -ForegroundColor Gray
    Write-Host '  或 msbuild mycaxa.vcxproj -p:Configuration=Debug-VS2022 -p:Platform=x64' -ForegroundColor Gray
    Write-Host ''
    exit 1
}

Write-Host ''
Write-Host '下一步：在 CAXA 中加载此插件' -ForegroundColor Cyan
Write-Host '  1. 启动 CAXA' -ForegroundColor Gray
Write-Host '  2. 命令行输入:  CRXLOAD' -ForegroundColor Gray
Write-Host ('  3. 在文件选择对话框中粘贴路径:  ' + $found) -ForegroundColor Gray
Write-Host '  4. 加载成功后执行 CrossCenter 等命令' -ForegroundColor Gray
Write-Host ''
Write-Host '若要 F5 启动 CAXA + 自动加载：在 my_caxa\configs\*.props 中设置 CAXA_HOST。' -ForegroundColor Gray
exit 0
