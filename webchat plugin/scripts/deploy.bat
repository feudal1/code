@echo off
setlocal
rem Deploy the webchat plugin into the local KiraAI install via a directory
rem junction, so edits in this repo take effect immediately (restart to load).

set "SCRIPT_DIR=%~dp0"
set "PLUGIN_SRC=%SCRIPT_DIR%..\plugin"
set "LINK_NAME=webchat_plugin"

rem Locate KiraAI: repo sibling first, then known install locations
set "KIRA_DIR="
for %%I in ("%SCRIPT_DIR%..\..\..\KiraAI" "E:\code\KiraAI" "C:\othercode\KiraAI-2.34.2\KiraAI-2.34.2") do (
    if not defined KIRA_DIR if exist "%%~fI\data" set "KIRA_DIR=%%~fI"
)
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

echo [deploy] done. Restart KiraAI (run: kira) to load the plugin.
endlocal
