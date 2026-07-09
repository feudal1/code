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

# 读所有尺寸
result = call_tool('ai_read_all_feature_dimensions', {})
dims = result.get('featureDimensions', [])

# 按特征名分组
by_feature = {}
for d in dims:
    feat = d.get('featureName', '?')
    if feat not in by_feature:
        by_feature[feat] = []
    full = d.get('dimensionFullName', '')
    # 去重
    if not any(x['dimensionFullName'] == full for x in by_feature[feat]):
        by_feature[feat].append(d)

print(f'\n共 {len(dims)} 条尺寸，按特征分组：\n')
for feat, items in by_feature.items():
    print(f'【{feat}】({len(items)}条)')
    for d in items:
        print(f"  {d['dimensionName']:8s} = {d['valueMm']:>10} mm  ({d['valueType']})")
    print()
