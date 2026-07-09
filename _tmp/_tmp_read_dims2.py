# -*- coding: utf-8 -*-
import json, urllib.request

BASE = 'http://127.0.0.1:8789/api/sw-command-bridge'

def call_bridge(payload):
    body = json.dumps(payload, ensure_ascii=False).encode('utf-8')
    req = urllib.request.Request(BASE, data=body,
                                 headers={'Content-Type': 'application/json; charset=utf-8'})
    with urllib.request.urlopen(req, timeout=30) as resp:
        return json.loads(resp.read().decode('utf-8'))

part_path = r'E:\cqh-图纸\流水线-汇总\滚筒输送\动力800x3030\动力800x3030x750\台面\L3000x120链条护板.SLDPRT'

# 读取草图尺寸
r = call_bridge({
    'action': 'ai_read_all_feature_dimensions',
    'documentPath': part_path
})
print(json.dumps(r, ensure_ascii=False, indent=2))
