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

# 当前文档
result = call_sw('get_active_document_path')
print('当前文档:', result.get('activeDocumentPath'))

# 用 apply_fixed_beam_equations 触发，可能装配体里有"固定梁"
print('\n试 get_bound_assembly...')
result = call_sw('get_bound_assembly')
print(json.dumps(result, indent=2, ensure_ascii=False)[:500])
