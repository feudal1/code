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

# 读所有尺寸
result = call_tool('ai_read_all_feature_dimensions', {})
dims = result.get('featureDimensions', [])

# 找值为32的尺寸
print('值为32的尺寸:')
found = False
for d in dims:
    if abs(d.get('valueMm', 0) - 32) < 0.01:
        found = True
        print(f"  {d['featureName']} | {d['dimensionName']} = {d['valueMm']} mm")
        print(f"    {d['dimensionFullName']}")

if not found:
    print('  (没有找到32的尺寸)')

# 显示所有草图的尺寸（按特征+草图分类）
print('\n\n所有草图/特征的尺寸:')
by_feature = {}
for d in dims:
    feat = d.get('featureName', '?')
    if feat not in by_feature:
        by_feature[feat] = {}
    full = d.get('dimensionFullName', '')
    if full not in by_feature[feat]:
        by_feature[feat][full] = d

for feat, items in by_feature.items():
    if '草图' in feat:
        print(f'\n【{feat}】')
        for full, d in items.items():
            print(f"  {d['dimensionName']:12s} = {d['valueMm']:>10} mm  ({d['valueType']})")
