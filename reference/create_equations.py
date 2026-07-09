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

print('=== 1. 修改总长为3000 ===')
result = call_sw('apply_part_equation', equationVariable='梁长', equationValue='3000', applyNow=True)
print(f"结果: {result.get('success')} - {result.get('message')}")

print('\n=== 2. 创建方程式 ===')
# 创建"离边"变量
result = call_sw('apply_part_equation', equationVariable='离边', equationValue='42.5', applyNow=False)
print(f"离边: {result.get('success')} - {result.get('message')}")

# 创建"中心距"变量  
result = call_sw('apply_part_equation', equationVariable='中心距', equationValue='95', applyNow=False)
print(f"中心距: {result.get('success')} - {result.get('message')}")

print('\n=== 3. 验证方程式 ===')
result = call_sw('list_part_equations')
for eq in result.get('equations', []):
    print(f"  {eq['variable']} = {eq['value']}")
