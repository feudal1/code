# -*- coding: utf-8 -*-
import json, urllib.request, sys

BASE = 'http://127.0.0.1:8789/api/sw-command-bridge'

def call_bridge(payload):
    body = json.dumps(payload, ensure_ascii=False).encode('utf-8')
    req = urllib.request.Request(BASE, data=body,
                                 headers={'Content-Type': 'application/json; charset=utf-8'})
    with urllib.request.urlopen(req, timeout=600) as resp:
        return json.loads(resp.read().decode('utf-8'))

# 单个关联：参数从命令行传入
# python link_single.py D1@草图1 总长
dim = sys.argv[1] if len(sys.argv) > 1 else 'D1@草图1'
var = sys.argv[2] if len(sys.argv) > 2 else '总长'

# 尺寸全名需要包含 @PartName.Part
dim_full = dim if '@' in dim and '.Part' in dim else f"{dim}@滚筒固定梁2230.Part"

print(f'关联: {dim_full} -> {var}')
print('请在 SolidWorks 弹窗中点击"是"...')
r = call_bridge({
    'action': 'call_tool',
    'toolName': 'ai_link_dimension_to_equation',
    'arguments': {
        'dimensionFullName': dim_full,
        'variableName': var,
        'applyNow': True,
    }
})
print(f'结果: {json.dumps(r, ensure_ascii=False)}')
