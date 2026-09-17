@echo off
rem 天津风 GPT-SoVITS 训练启动(远程 192.168.1.10)
cd /d E:\code\code\my_python
set PATH=E:\code\code\my_python\.venv\Scripts;%PATH%
rem schtasks 拉起的进程默认 GBK 编码,rich 进度条画 '•' 会直接 UnicodeEncodeError
set PYTHONIOENCODING=utf-8
set PYTHONUTF8=1
if not exist ptools\tts\amatsukaze_train mkdir ptools\tts\amatsukaze_train
.venv\Scripts\python.exe ptools\tts\train_amatsukaze.py all > ptools\tts\amatsukaze_train\train_all.log 2>&1
