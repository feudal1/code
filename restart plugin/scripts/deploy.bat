@echo off
setlocal
set "SCRIPT_DIR=%~dp0"
set "PLUGIN_SRC=%SCRIPT_DIR%..\plugin"
set "LINK_NAME=restart_plugin"

for %%I in ("%SCRIPT_DIR%..\..\..\KiraAI") do set "KIRA_DIR=%%~fI"
if not exist "%KIRA_DIR%\data" set "KIRA_DIR=E:\code\KiraAI"
if not exist "%KIRA_DIR%\data" (
    echo [deploy] KiraAI install not found. Edit KIRA_DIR in this script.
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

echo [deploy] done. Restart KiraAI (run: kira) to load the plugin.
endlocal
