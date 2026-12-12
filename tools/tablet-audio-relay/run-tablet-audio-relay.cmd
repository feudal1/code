@echo off
cd /d E:\code\tools\tablet-audio-relay
if not exist "%TEMP%\node-reports" mkdir "%TEMP%\node-reports"
set NODE_OPTIONS=--report-on-fatalerror --report-directory=%TEMP%\node-reports
if not exist node_modules (
  D:\nodejs\npm.cmd install >> "%TEMP%\tablet-audio-relay-out.log" 2>>&1
)
echo ===== start %DATE% %TIME% =====>> "%TEMP%\tablet-audio-relay-watchdog.log"
D:\nodejs\node.exe server.mjs >> "%TEMP%\tablet-audio-relay-out.log" 2>> "%TEMP%\tablet-audio-relay-err.log"
echo ===== exit %ERRORLEVEL% %DATE% %TIME% =====>> "%TEMP%\tablet-audio-relay-watchdog.log"