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

# 打开正确的固定梁零件
part_path = r'E:\cqh-图纸\流水线-汇总\滚筒输送\动力800x3030\动力800x3030x750\台面\滚筒固定3030.SLDPRT'
result = call_sw('open_document', documentPath=part_path)
print('打开零件:', result.get('success'), result.get('message'))
print('零件:', result.get('resolvedPartName'))

# 读取所有尺寸
result = call_sw('ai_read_all_feature_dimensions')
dims = result.get('featureDimensions', [])

# 过滤草图1的尺寸（去重）
seen = set()
sketch1 = []
for d in dims:
    full_name = d.get('dimensionFullName', '')
    if '@草图1@' in full_name and full_name not in seen:
        seen.add(full_name)
        sketch1.append(d)

print('\n草图1尺寸:')
for d in sketch1:
    print(f"  {d['dimensionName']} = {d['valueMm']} mm")

print('\n当前方程式:')
result = call_sw('list_part_equations')
for eq in result.get('equations', []):
    print(f"  {eq['variable']} = {eq['value']}")
