@echo off
setlocal EnableExtensions
chcp 65001 >nul 2>&1
cd /d "%~dp0my_python"

set "PY=%~dp0my_python\.venv\Scripts\python.exe"
if not exist "%PY%" set "PY=python"

if "%~1"=="" (
    echo Direct TTS: say.bat "text to speak"  ^(no LLM, no API key needed^)
    exit /b 1
)
"%PY%" -m game_buddy.say %*

endlocal
exit /b %ERRORLEVEL%
