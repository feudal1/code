import urllib.request
import json

def call_tool(name, arguments=None):
    data = {
        'action': 'call_tool',
        'toolName': name,
        'suppressUserDialogs': True,
        'arguments': arguments or {}
    }
    req = urllib.request.Request(
        'http://127.0.0.1:8789/api/sw-command-bridge',
        data=json.dumps(data).encode(),
        headers={'Content-Type': 'application/json'}
    )
    return json.loads(urllib.request.urlopen(req).read())

# 读取草图1尺寸的全名
result = call_tool('ai_read_all_feature_dimensions', {})
dims = result.get('featureDimensions', [])
seen = set()
print('草图1尺寸全名:')
for d in dims:
    full = d.get('dimensionFullName', '')
    if '@草图1@' in full and full not in seen:
        seen.add(full)
        print(f"  {d['dimensionName']} = {d['valueMm']} | {full}")
