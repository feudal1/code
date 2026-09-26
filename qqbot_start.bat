@echo off
setlocal
cd /d E:\code\code\my_python
call .venv\Scripts\activate.bat
python -m qqbot_bridge start
endlocal

