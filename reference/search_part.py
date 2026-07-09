import urllib.request
import json
import os

def call_sw(action, **kwargs):
    data = {'action': action, 'suppressUserDialogs': True, **kwargs}
    req = urllib.request.Request(
        'http://127.0.0.1:8789/api/sw-command-bridge',
        data=json.dumps(data).encode(),
        headers={'Content-Type': 'application/json'}
    )
    return json.loads(urllib.request.urlopen(req).read())

# 用通配符搜索文件
base_path = r'E:\cqh-图纸\流水线-汇总\滚筒输送\动力800x3030\动力800x3030x750\台面'
print(f'搜索目录: {base_path}')

# 列出所有SLDPRT文件
sldprt_files = []
for root, dirs, files in os.walk(base_path):
    for f in files:
        if f.endswith('.SLDPRT'):
            sldprt_files.append(os.path.join(root, f))

print(f'\n找到 {len(sldprt_files)} 个零件文件:')
for f in sldprt_files:
    print(f'  {f}')
