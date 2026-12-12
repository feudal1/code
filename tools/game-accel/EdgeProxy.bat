@echo off
REM Edge / browser-only proxy switch (writes HKCU Internet Settings, Edge picks it up live).
REM Usage:
REM   EdgeProxy.bat              on for 20 min, 127.0.0.1:7890
REM   EdgeProxy.bat 7897 30      on for 30 min, port 7897
REM   EdgeProxy.bat off          restore immediately
REM NOTE: keep this file ASCII-only. A UTF-8/GBK mixed .bat makes cmd re-run itself.
setlocal
set "PS=%~dp0browser-proxy.ps1"
if /i "%~1"=="off" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%PS%" -Off
    goto :done
)
set "PORT=%~1"
if "%PORT%"=="" set "PORT=7890"
set "MIN=%~2"
if "%MIN%"=="" set "MIN=20"
powershell -NoProfile -ExecutionPolicy Bypass -File "%PS%" -Port %PORT%
start "" conhost --headless powershell -NoProfile -ExecutionPolicy Bypass -File "%PS%" -Off -AfterMinutes %MIN% >nul 2>&1
echo Browser proxy on 127.0.0.1:%PORT%, auto restore in %MIN% min.
echo Restore now: EdgeProxy.bat off
:done
