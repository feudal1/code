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

# 列出装配体零件
result = call_sw('list_assembly_part_file_paths')
if result.get('assemblyPartFileRows'):
    for row in result['assemblyPartFileRows']:
        if '固定' in row.get('partName', '') or '固定' in row.get('partPath', ''):
            print(f"找到固定梁: {row.get('partName')} - {row.get('partPath')}")
else:
    print("没有找到零件，或输出格式不同")
    print(json.dumps(result, indent=2, ensure_ascii=False)[:1000])
