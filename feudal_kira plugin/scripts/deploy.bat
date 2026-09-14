@echo off
setlocal
set "SCRIPT_DIR=%~dp0"
set "PLUGIN_SRC=%SCRIPT_DIR%..\plugin"
set "LINK_NAME=feudal_kira"

rem 候选 KiraAI 安装目录：仓库根同级 → 本机 C 盘实例 → 真机 E 盘
set "KIRA_DIR="
for %%I in ("%SCRIPT_DIR%..\..\..\KiraAI") do if exist "%%~fI\data" set "KIRA_DIR=%%~fI"
if not defined KIRA_DIR if exist "C:\othercode\KiraAI-2.34.2\KiraAI-2.34.2\data" set "KIRA_DIR=C:\othercode\KiraAI-2.34.2\KiraAI-2.34.2"
if not defined KIRA_DIR if exist "E:\code\KiraAI\data" set "KIRA_DIR=E:\code\KiraAI"
if not defined KIRA_DIR (
    echo [deploy] KiraAI install not found. Edit KIRA_DIR candidates in this script.
    exit /b 1
)

set "LINK_TARGET=%KIRA_DIR%\data\plugins\%LINK_NAME%"

if not exist "%PLUGIN_SRC%\main.py" (
    echo [deploy] plugin source not found: %PLUGIN_SRC%
    exit /b 1
)

if exist "%LINK_TARGET%" (
    echo [deploy] already deployed: %LINK_TARGET%
) else (
    mklink /J "%LINK_TARGET%" "%PLUGIN_SRC%" >nul || exit /b 1
    echo [deploy] junction created: %LINK_TARGET% -^> %PLUGIN_SRC%
)

echo [deploy] KiraAI: %KIRA_DIR%
echo [deploy] done. Restart KiraAI (run: kira) to load the plugin.
endlocal
