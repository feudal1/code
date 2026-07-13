# 简易 SW 桥调用器：用 Python requests，彻底绕开 PS 引号/编码。
# 用法:
#   python _tmp_scripts/sw_call.py ping
#   python _tmp_scripts/sw_call.py list_actions
#   python _tmp_scripts/sw_call.py list_assembly_part_file_paths keyword=链条护板
import io, json, sys, urllib.request
# 强制 stdout 用 UTF-8，绕过 Cursor 终端默认 GBK
try:
    sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf-8', errors='replace', line_buffering=True)
except Exception:
    pass

DEFAULT_URL = 'http://127.0.0.1:8789'

def usage():
    print('Usage:')
    print('  sw_call.py [url=URL] ping')
    print('  sw_call.py [url=URL] list_actions')
    print('  sw_call.py [url=URL] list_assembly_part_file_paths keyword=xxx')
    print('Examples:')
    print('  sw_call.py url=http://127.0.0.1:8789 ping')
    print('  sw_call.py url=http://192.168.50.10:8789 get_active_document_path')

def to_body(args):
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
    args = sys.argv[1:]
    if not args or args[0] in ('-h', '--help'):
        usage()
        return
    url = DEFAULT_URL
    if args and args[0].startswith('url='):
        url = args.pop(0)[4:]
    body = to_body(args)
    data = json.dumps(body, ensure_ascii=False).encode('utf-8')
    req = urllib.request.Request(url, data=data, method='POST',
                                 headers={'Content-Type': 'application/json; charset=utf-8'})
    try:
        with urllib.request.urlopen(req, timeout=30) as r:
            raw = r.read().decode('utf-8', errors='replace')
    except urllib.error.HTTPError as e:
        raw = e.read().decode('utf-8', errors='replace')
    except Exception as e:
        print(json.dumps({'success': False, 'message': f'request failed: {e}'}, ensure_ascii=False, indent=2))
        return
    try:
        parsed = json.loads(raw)
        print(json.dumps(parsed, ensure_ascii=False, indent=2))
    except Exception:
        print(raw)

if __name__ == '__main__':
    main()