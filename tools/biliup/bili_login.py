# -*- coding: utf-8 -*-
import os, sys, io
sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8")
from bilitool.login.login_bili import LoginBili
import qrcode

login = LoginBili()
url, auth_code = login.get_tv_qrcode_url_and_auth_code()
img = qrcode.make(url)
path = r"E:\code\tools\biliup\bili_login_qr.png"
img.save(path)
print("QR saved:", path, flush=True)
print("URL:", url, flush=True)
os.startfile(path)
login.verify_login(auth_code, True)
