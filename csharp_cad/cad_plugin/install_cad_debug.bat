@echo off
rem ============================================
rem  install_cad_debug.bat - 安装/注册 AutoCAD CAD 插件（Debug 版）
rem  注册的是 Debug 构建: bin\Debug\net48\cad_loader.dll
rem  （cad_loader 是热重载壳，业务核心在 core\ 槽目录中按需加载）
rem  用法:
rem    install_cad_debug.bat        注册插件（自动请求管理员权限）
rem    install_cad_debug.bat build  先 dotnet build -c Debug 再注册
rem ============================================
chcp 65001 >nul
setlocal
cd /d "%~dp0"

if /i "%~1"=="build" (
    echo [1/2] dotnet build -c Debug ...
    dotnet build cad_plugin.csproj -c Debug
    if errorlevel 1 (
        echo [失败] 编译失败，请先修复编译错误。
        pause
        exit /b 1
    )
)

set "REGISTER=%~dp0register.ps1"
if not exist "%REGISTER%" (
    echo [错误] 未找到 register.ps1: %REGISTER%
    pause
    exit /b 1
)

echo [2/2] 调用 register.ps1 注册 AutoCAD 插件（会弹出 UAC 管理员确认）...
powershell -NoProfile -ExecutionPolicy Bypass -File "%REGISTER%"
echo.
echo 完成。启动 AutoCAD 后输入 HELLO 验证插件，CAD_HOTRELOAD 手动热重载。
echo.
pause
