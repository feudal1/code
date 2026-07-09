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

print('=== 使用 apply_fixed_beam_equations ===')
print('参数: 总长=3000, 中心距=95')
result = call_sw('apply_fixed_beam_equations',
    designLengthMm=3000,
    centerDistanceMm=95,
    toothKey='11'
)
print(f"成功: {result.get('success')}")
print(f"消息: {result.get('message')}")
print(f"更新: {result.get('fixedBeamEquationUpdates')}")

print('\n=== 当前方程式 ===')
result = call_sw('list_part_equations')
for eq in result.get('equations', []):
    print(f"  {eq['variable']} = {eq['value']}")
