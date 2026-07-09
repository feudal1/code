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

# 命名 D4 为孔数
result = call_tool('rename_dimension', {
    'dimensionFullName': 'D4@草图1',
    'newName': '孔数'
})
print(f"D4 → 孔数: {result.get('success')} - {result.get('message')}")

# 同时把草图1剩下的也命名一下
result = call_tool('rename_dimension', {
    'dimensionFullName': 'D5@草图1',
    'newName': '安装孔高'
})
print(f"D5 → 安装孔高: {result.get('success')} - {result.get('message')}")

result = call_tool('rename_dimension', {
    'dimensionFullName': 'D7@草图1',
    'newName': '总长一半'
})
print(f"D7 → 总长一半: {result.get('success')} - {result.get('message')}")

result = call_tool('rename_dimension', {
    'dimensionFullName': 'D8@草图1',
    'newName': '安装孔径'
})
print(f"D8 → 安装孔径: {result.get('success')} - {result.get('message')}")

# 验证
print('\n草图1最终尺寸:')
result = call_tool('ai_read_all_feature_dimensions', {})
dims = result.get('featureDimensions', [])
seen = set()
for d in dims:
    full = d.get('dimensionFullName', '')
    if '@草图1@' in full and full not in seen:
        seen.add(full)
        name = d.get('dimensionName', '?')
        value = d.get('valueMm', 0)
        print(f"  {name:8s} = {value:>10} mm")
