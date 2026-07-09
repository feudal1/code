import urllib.request
import json

def call_sw(action, **kwargs):
    data = {'action': action, 'suppressUserDialogs': True, **kwargs}
    req = urllib.request.Request(
        'http://127.0.0.1:8789/api/sw-command-bridge',
        data=json.dumps(data).encode(),
        headers={'Content-Type': 'application/json'}
    )
    return json.loads(urllib.request.urlopen(req).read())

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

# 当前文档（已打开）
result = call_sw('get_active_document_path')
print(f'当前文档: {result.get("activeDocumentPath")}')

# 草图1尺寸命名
dimensions = [
    ('D1@草图1', '总长'),
    ('D2@草图1', '梁长'),
    ('D3@草图1', '离边'),
    ('D6@草图1', '中心距'),
]

print('\n重命名尺寸:')
for dim_name, new_name in dimensions:
    result = call_tool('rename_dimension', {
        'dimensionFullName': dim_name,
        'newName': new_name
    })
    status = '✓' if result.get('success') else '✗'
    print(f'  {status} {dim_name} → {new_name}: {result.get("message", "")}')

# 验证
print('\n验证尺寸:')
result = call_tool('ai_read_all_feature_dimensions', {})
dims = result.get('featureDimensions', [])
seen = set()
for d in dims:
    full = d.get('dimensionFullName', '')
    name = d.get('dimensionName', '')
    if '@草图1@' in full and name in ['总长', '梁长', '离边', '中心距', 'D1', 'D2', 'D3', 'D6'] and full not in seen:
        seen.add(full)
        print(f"  {name} = {d['valueMm']} mm")
