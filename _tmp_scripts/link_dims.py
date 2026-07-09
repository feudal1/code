# -*- coding: utf-8 -*-
import json, urllib.request

BASE = 'http://127.0.0.1:8789/api/sw-command-bridge'

def call_bridge(payload):
    body = json.dumps(payload, ensure_ascii=False).encode('utf-8')
    req = urllib.request.Request(BASE, data=body,
                                 headers={'Content-Type': 'application/json; charset=utf-8'})
    with urllib.request.urlopen(req, timeout=300) as resp:
        raw = resp.read().decode('utf-8')
        return json.loads(raw)

links = [
    ('D1@草图1@滚筒固定梁2230.Part', '总长'),
    ('D2@草图1@滚筒固定梁2230.Part', '中心距'),
    ('D3@草图1@滚筒固定梁2230.Part', '离边'),
]

for dim_full, var in links:
    print(f'正在关联: {dim_full} -> {var} ...')
    r = call_bridge({
        'action': 'call_tool',
        'toolName': 'ai_link_dimension_to_equation',
        'arguments': {
            'dimensionFullName': dim_full,
            'variableName': var,
            'applyNow': True,
        }
    })
    print(f'  结果: {json.dumps(r, ensure_ascii=False)}')
    print()
