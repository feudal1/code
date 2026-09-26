@echo off
cd /d E:\code\code\my_python
chcp 65001 >nul
set PATH=E:\code\code\my_python\.venv\Scripts;%PATH%
set GSV_VERSION=v2
set GSV_EPOCHS=30
set PYTHONIOENCODING=utf-8
set PYTHONUTF8=1
if not exist ptools\tts\amatsukaze_train mkdir ptools\tts\amatsukaze_train
.venv\Scripts\python.exe ptools\tts\train_amatsukaze.py get_semantic > ptools\tts\amatsukaze_train\train_v2.log 2>&1
.venv\Scripts\python.exe ptools\tts\train_amatsukaze.py s2 >> ptools\tts\amatsukaze_train\train_v2.log 2>&1
