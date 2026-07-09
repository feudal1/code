# -*- coding: utf-8 -*-
import json, urllib.request

BASE = 'http://127.0.0.1:8789/api/sw-command-bridge'

def call_bridge(payload):
    body = json.dumps(payload, ensure_ascii=False).encode('utf-8')
    req = urllib.request.Request(BASE, data=body,
                                 headers={'Content-Type': 'application/json; charset=utf-8'})
    with urllib.request.urlopen(req, timeout=30) as resp:
        return json.loads(resp.read().decode('utf-8'))

# 1. 获取当前装配体路径
r = call_bridge({'action': 'get_active_document_path', 'arguments': {}})
print("当前文档:", r.get('activeDocumentPath', 'N/A'))

asm_path = r.get('activeDocumentPath', '')
if not asm_path:
    print("无法获取当前文档")
    exit()

# 2. 进入链条护板编辑模式
r = call_bridge({
    'action': 'edit_assembly_component',
    'documentPath': asm_path,
    'partName': '链条护板'
})
print(json.dumps(r, ensure_ascii=False, indent=2))

import time
time.sleep(2)

# 3. 现在可以操作当前活动零件的方程式了
updates = [
    ('"总长"', '3000'),
    ('"离边"', '60'),
    ('"中心距"', '120'),
    ('"孔数"', '25'),
]

for var, val in updates:
    r = call_bridge({
        'action': 'apply_part_equation',
        'equationVariable': var,
        'equationValue': val
    })
    print(f"{var} = {val}: {r.get('success')} - {r.get('message', '')}")
