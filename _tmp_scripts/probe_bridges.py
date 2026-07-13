# 扫描候选 SW 桥地址，逐个 ping
import json, urllib.request, urllib.error, socket

CANDIDATES = [
    'http://127.0.0.1:8789',
    'http://127.0.0.1:8787',
    'http://127.0.0.1:8790',
    'http://127.0.0.1:8791',
    'http://localhost:8789',
    'http://host.docker.internal:8789',
]

# 本机网卡地址
def my_ips():
    out = []
    try:
        for info in socket.getaddrinfo(socket.gethostname(), None):
            fam, *_, sa = info
            ip = sa[0]
            if fam == socket.AF_INET and not ip.startswith('127.'):
                out.append(ip)
    except Exception:
        pass
    # 常见 vmware 网段
    for prefix in ('192.168.50.', '192.168.80.', '192.168.10.'):
        # 假设 .1 / .10 / .100 是宿主机/邻居
        for last in ('1', '10', '100', '101'):
            out.append(prefix + last)
    return sorted(set(out))

for ip in my_ips():
    CANDIDATES.append(f'http://{ip}:8789')
    CANDIDATES.append(f'http://{ip}:8787')

def ping(url, timeout=2):
    try:
        req = urllib.request.Request(url, data=b'{"action":"ping"}',
                                     headers={'Content-Type': 'application/json'},
                                     method='POST')
        with urllib.request.urlopen(req, timeout=timeout) as r:
            return r.status, r.read().decode('utf-8', errors='replace')[:200]
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode('utf-8', errors='replace')[:200]
    except Exception as e:
        return None, str(e)[:200]

print('=== probing SW bridges ===')
ok = []
for url in CANDIDATES:
    code, body = ping(url)
    if code and 200 <= code < 300:
        print(f'[OK ] {url:<45}  -> {body}')
        ok.append(url)
    else:
        # 只打印连得上的或拒绝的，timeout 跳过
        if 'refused' in body.lower() or 'actively' in body.lower() or 'reset' in body.lower():
            print(f'[RFS] {url:<45}  -> refused')
        # 其它（超时/不可达）静默

print()
print(f'=== summary: {len(ok)} bridge(s) reachable ===')
for u in ok:
    print(' ', u)