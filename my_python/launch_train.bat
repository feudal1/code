@echo off
cd /d E:\code\code\my_python
chcp 65001 >nul
set PATH=E:\code\code\my_python\.venv\Scripts;%PATH%
set PYTHONIOENCODING=utf-8
set PYTHONUTF8=1
if not exist ptools\tts\amatsukaze_train mkdir ptools\tts\amatsukaze_train
.venv\Scripts\python.exe ptools\tts\train_amatsukaze.py all > ptools\tts\amatsukaze_train\train_all.log 2>&1
