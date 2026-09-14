@echo off
setlocal
set "LINK_NAME=feudal_kira"

rem 与 deploy.bat 相同的候选 KiraAI 安装目录
set "KIRA_DIR="
for %%I in ("%~dp0..\..\..\KiraAI") do if exist "%%~fI\data" set "KIRA_DIR=%%~fI"
if not defined KIRA_DIR if exist "C:\othercode\KiraAI-2.34.2\KiraAI-2.34.2\data" set "KIRA_DIR=C:\othercode\KiraAI-2.34.2\KiraAI-2.34.2"
if not defined KIRA_DIR if exist "E:\code\KiraAI\data" set "KIRA_DIR=E:\code\KiraAI"
if not defined KIRA_DIR (
    echo [undeploy] KiraAI install not found.
    exit /b 1
)

set "LINK_TARGET=%KIRA_DIR%\data\plugins\%LINK_NAME%"

if exist "%LINK_TARGET%" (
    rmdir "%LINK_TARGET%" && echo [undeploy] removed: %LINK_TARGET%
) else (
    echo [undeploy] not deployed.
)
endlocal
