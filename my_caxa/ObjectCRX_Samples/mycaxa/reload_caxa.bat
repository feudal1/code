@echo off
rem ============================================
rem  reload_caxa.bat - CAXA 插件热重载一条龙
rem  编译 mycaxa.crx → 部署 core 槽 → caxa_loader 卸载旧版并加载新版
rem  前置（一次性）：CAXA 命令行执行 CRXLOAD 加载 caxa_loader.crx
rem  可选参数: -Config Debug-VS2022 / -SkipBuild / -BuildOnly
rem ============================================
chcp 65001 >nul
setlocal
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0..\..\..\.vscode\scripts\reload-caxa.ps1" %*
echo.
pause
