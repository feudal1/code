@echo off
setlocal
rem KiraAI autostart: probe port, launch with bundled venv if down, wait until ready.
rem Prints: KIRA_ALREADY_UP | KIRA_UP | KIRA_STARTING | KIRA_START_FAILED | KIRA_NOT_FOUND | KIRA_NO_VENV
set "PORT=5267"
set "URL=http://127.0.0.1:%PORT%/"
set "LOGREL=data\kira_autostart.log"

rem Keep in sync with feudal_kira plugin/scripts/deploy.bat candidates
set "KIRA_DIR="
if exist "C:\code\KiraAI\data" set "KIRA_DIR=C:\code\KiraAI"
if not defined KIRA_DIR if exist "C:\othercode\KiraAI-2.34.2\KiraAI-2.34.2\data" set "KIRA_DIR=C:\othercode\KiraAI-2.34.2\KiraAI-2.34.2"
if not defined KIRA_DIR if exist "E:\code\KiraAI\data" set "KIRA_DIR=E:\code\KiraAI"
if not defined KIRA_DIR (
    echo KIRA_NOT_FOUND
    exit /b 2
)

curl -s -o NUL -m 2 "%URL%" && (
    echo KIRA_ALREADY_UP
    exit /b 0
)

if not exist "%KIRA_DIR%\venv\Scripts\python.exe" (
    echo KIRA_NO_VENV
    exit /b 3
)

echo KIRA_STARTING %KIRA_DIR%
rem --disable-webui-auth：免令牌模式（Electron kira:start 与 kira-noauth.bat 同款），
rem 不带的话 WebUI 开鉴权并绑 0.0.0.0，本机插件/嵌入页全 401
start "KiraAI" /min cmd /c "cd /d %KIRA_DIR% && venv\Scripts\python.exe main.py --disable-webui-auth > %LOGREL% 2>&1"

set /a TRIES=0
:wait
%SystemRoot%\System32\ping.exe -n 4 127.0.0.1 >nul
curl -s -o NUL -m 2 "%URL%" && (
    echo KIRA_UP
    exit /b 0
)
set /a TRIES+=1
if %TRIES% lss 30 goto :wait
echo KIRA_START_FAILED log=%KIRA_DIR%\%LOGREL%
exit /b 1
