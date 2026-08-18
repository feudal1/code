@echo off
rem ============================================
rem  uninstall_cad_debug.bat - 卸载 AutoCAD CAD 插件注册
rem ============================================
chcp 65001 >nul
setlocal
cd /d "%~dp0"

set "UNREGISTER=%~dp0unregister.ps1"
if not exist "%UNREGISTER%" (
    echo [错误] 未找到 unregister.ps1: %UNREGISTER%
    pause
    exit /b 1
)

echo 调用 unregister.ps1 卸载 AutoCAD 插件（会弹出 UAC 管理员确认）...
powershell -NoProfile -ExecutionPolicy Bypass -File "%UNREGISTER%"
echo.
echo 完成。请重启 AutoCAD 使卸载生效。
echo.
pause
