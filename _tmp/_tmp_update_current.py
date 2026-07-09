# -*- coding: utf-8 -*-
import json, urllib.request

BASE = 'http://127.0.0.1:8789/api/sw-command-bridge'

def call_bridge(payload):
    body = json.dumps(payload, ensure_ascii=False).encode('utf-8')
    req = urllib.request.Request(BASE, data=body,
                                 headers={'Content-Type': 'application/json; charset=utf-8'})
    with urllib.request.urlopen(req, timeout=30) as resp:
        return json.loads(resp.read().decode('utf-8'))

# 重载插件
r = call_bridge({'action': 'reload_plugin'})
print("reload:", r.get('success'), r.get('message', ''))

import time
time.sleep(2)

# 不传 documentPath，操作当前活动文档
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
