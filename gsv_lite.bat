@echo off
setlocal EnableExtensions
chcp 65001 >nul 2>&1
cd /d "%~dp0my_python"

set "PY=%~dp0my_python\.venv\Scripts\python.exe"
if not exist "%PY%" set "PY=python"

echo 启动常驻 gsv-tts-lite（http://127.0.0.1:8790 ，模型只加载一次）
"%PY%" -m game_buddy.gsv_lite_server %*

endlocal
exit /b %ERRORLEVEL%
