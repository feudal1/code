# -*- coding: utf-8 -*-
import json, urllib.request, sys

BASE = 'http://127.0.0.1:8789/api/sw-command-bridge'

def call_bridge(payload):
    body = json.dumps(payload, ensure_ascii=False).encode('utf-8')
    req = urllib.request.Request(BASE, data=body,
                                 headers={'Content-Type': 'application/json; charset=utf-8'})
    with urllib.request.urlopen(req, timeout=300) as resp:
        raw = resp.read().decode('utf-8')
        return json.loads(raw)

r = call_bridge({
    'action': 'call_tool',
    'toolName': 'ai_read_all_feature_dimensions',
    'arguments': {}
})

if not r.get('success'):
    print('Failed:', r.get('message'))
    sys.exit(1)

dims = r.get('featureDimensions', [])

# Write full results to file
with open('e:\\code\\code\\_tmp_dims_output.txt', 'w', encoding='utf-8') as f:
    # Sketch1 dims
    sketch1_dims = [d for d in dims if d.get('featureName') == '草图1']
    f.write('=== 草图1 尺寸 ===\n')
    for d in sketch1_dims:
        f.write(f"  {d['dimensionName']}: {d['dimensionFullName']} = {d['valueMm']} mm ({d['valueType']})\n")
    f.write('\n=== 所有特征 ===\n')
    features = {}
    for d in dims:
        fn = d.get('featureName', '')
        if fn not in features:
            features[fn] = []
        features[fn].append(d)
    for fn, fdims in features.items():
        f.write(f"  {fn}: {len(fdims)} dims\n")

    # Also write all dims for reference
    f.write('\n=== 全部尺寸明细 ===\n')
    for d in dims:
        f.write(f"  {d['featureName']} | {d['dimensionName']} | {d['dimensionFullName']} | {d['valueMm']} | {d['valueType']}\n")

print('Done, written to _tmp_dims_output.txt')
