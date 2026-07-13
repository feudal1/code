# 简易 SW 桥调用器：用 Python requests，彻底绕开 PS 引号/编码。
# 用法:
#   python _tmp_scripts/sw_call.py ping
#   python _tmp_scripts/sw_call.py list_actions
#   python _tmp_scripts/sw_call.py list_assembly_part_file_paths keyword=链条护板
import json, sys, urllib.request

URL = 'http://127.0.0.1:8789'

def to_body(args):
    # 允许 "action=ping,keyword=xx" 这种 kv 形式
    if len(args) == 1 and args[0].lstrip().startswith('{'):
        return json.loads(args[0])
    out = {}
    for a in args:
        if '=' in a:
            k, v = a.split('=', 1)
            out[k] = v
    if 'action' not in out:
        out['action'] = args[0]
    return out

def main():
    body = to_body(sys.argv[1:])
    data = json.dumps(body, ensure_ascii=False).encode('utf-8')
    req = urllib.request.Request(URL, data=data, method='POST',
                                 headers={'Content-Type': 'application/json; charset=utf-8'})
    try:
        with urllib.request.urlopen(req, timeout=30) as r:
            raw = r.read().decode('utf-8', errors='replace')
    except urllib.error.HTTPError as e:
        raw = e.read().decode('utf-8', errors='replace')
    try:
        parsed = json.loads(raw)
        print(json.dumps(parsed, ensure_ascii=False, indent=2))
    except Exception:
        print(raw)

if __name__ == '__main__':
    main()