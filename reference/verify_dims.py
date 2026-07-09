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

# 当前文档
result = call_tool('get_active_document_path', {})
print(f'当前文档: {result.get("activeDocumentPath")}')
print(f'文件名: {result.get("activeDocumentFileName")}\n')

# 读取草图1所有尺寸（去重）
result = call_tool('ai_read_all_feature_dimensions', {})
dims = result.get('featureDimensions', [])

print('草图1尺寸:')
seen = set()
for d in dims:
    full = d.get('dimensionFullName', '')
    if '@草图1@' in full and full not in seen:
        seen.add(full)
        name = d.get('dimensionName', '?')
        value = d.get('valueMm', 0)
        print(f"  名字: {name:8s}  值: {value:>10} mm")

# 当前方程式
print('\n当前方程式:')
result = call_tool('list_part_equations', {})
for eq in result.get('equations', []):
    print(f"  {eq['variable']} = {eq['value']}")
if not result.get('equations'):
    print('  (无)')

# 已关联的尺寸（从记忆库）
print('\n尺寸-方程式关联记忆:')
result = call_tool('ai_list_dimension_equation_links', {})
for link in result.get('equationLinks', []):
    if '草图1' in link.get('dimensionFullName', ''):
        print(f"  {link.get('dimensionName')} → {link.get('variableName')}")
