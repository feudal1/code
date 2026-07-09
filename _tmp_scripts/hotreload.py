# -*- coding: utf-8 -*-
import json, urllib.request

BASE = 'http://127.0.0.1:8789/api/sw-command-bridge'

def call_bridge(payload):
    body = json.dumps(payload, ensure_ascii=False).encode('utf-8')
    req = urllib.request.Request(BASE, data=body,
                                 headers={'Content-Type': 'application/json; charset=utf-8'})
    with urllib.request.urlopen(req, timeout=60) as resp:
        return json.loads(resp.read().decode('utf-8'))

r = call_bridge({'action': 'call_tool', 'toolName': 'reload_plugin'})
print(json.dumps(r, ensure_ascii=False, indent=2))
