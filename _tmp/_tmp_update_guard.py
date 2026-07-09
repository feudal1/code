# -*- coding: utf-8 -*-
import json, urllib.request

BASE = 'http://127.0.0.1:8789/api/sw-command-bridge'

def call_bridge(payload):
    body = json.dumps(payload, ensure_ascii=False).encode('utf-8')
    req = urllib.request.Request(BASE, data=body,
                                 headers={'Content-Type': 'application/json; charset=utf-8'})
    with urllib.request.urlopen(req, timeout=30) as resp:
        return json.loads(resp.read().decode('utf-8'))

doc_path = r'E:\cqh-图纸\流水线-汇总\滚筒输送\动力800x3030\动力800x3030x750\台面\L2474x120链条护板.SLDPRT'

# 按公式更新：总长3000，离边60，中心距120，孔数25
updates = [
    ('"总长"', '3000'),
    ('"离边"', '60'),
    ('"中心距"', '120'),
    ('"孔数"', '25'),
]

for var, val in updates:
    r = call_bridge({
        'action': 'apply_part_equation',
        'documentPath': doc_path,
        'equationVariable': var,
        'equationValue': val
    })
    print(f"{var} = {val}: {r.get('success')} - {r.get('message', '')}")
