# -*- coding: utf-8 -*-
import json, urllib.request

BASE = 'http://127.0.0.1:8789/api/sw-command-bridge'

def call_bridge(payload):
    body = json.dumps(payload, ensure_ascii=False).encode('utf-8')
    req = urllib.request.Request(BASE, data=body,
                                 headers={'Content-Type': 'application/json; charset=utf-8'})
    with urllib.request.urlopen(req, timeout=30) as resp:
        return json.loads(resp.read().decode('utf-8'))

# 先列出方程式
r = call_bridge({
    'action': 'list_part_equations',
    'arguments': {
        'documentPath': r'E:\cqh-图纸\流水线-汇总\滚筒线\滚筒800x3030\滚筒800x3030x750\台面\L2474x120链条护板.SLDPRT'
    }
})
print(json.dumps(r, ensure_ascii=False, indent=2))
