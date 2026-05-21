@echo off
setlocal EnableExtensions
chcp 65001 >nul 2>&1
cd /d "%~dp0"

set "PY=%~dp0my_python\.venv\Scripts\python.exe"
if not exist "%PY%" set "PY=python"

if not exist "%~dp0run_game_buddy.py" (
    echo run_game_buddy.py not found. Put this bat in repo root ^(E:\code^).
    exit /b 1
)

if "%~1"=="" (
    echo 游戏陪玩助手: %PY% run_game_buddy.py loop
    echo Ctrl+C 退出。其它用法: start_game_buddy.bat once
    echo              start_game_buddy.bat chat "现在该往哪走"
    "%PY%" run_game_buddy.py loop
) else (
    echo 游戏陪玩助手: %PY% run_game_buddy.py %*
    "%PY%" run_game_buddy.py %*
)

endlocal
exit /b %ERRORLEVEL%
