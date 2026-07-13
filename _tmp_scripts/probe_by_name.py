# 用主机名直连 SW 桥
import json, socket, urllib.request, urllib.error

CANDIDATE_NAMES = [
    'PC-20251107PUIW',
    'DESKTOP-B3L9Q5A',
    'DESKTOP-B3L9Q5A.local',
    'PC-20251107PUIW.local',
]
PORTS = [8789, 8787, 8790, 8791]

def resolve(name):
    try:
        addrs = socket.getaddrinfo(name, None, type=socket.SOCK_STREAM)
        return sorted({a[4][0] for a in addrs})
    except socket.gaierror as e:
        return f'resolv err: {e}'

def probe(url):
    try:
        req = urllib.request.Request(url, data=b'{"action":"ping"}',
                                     headers={'Content-Type':'application/json'}, method='POST')
        with urllib.request.urlopen(req, timeout=2) as r:
            return True, r.read().decode('utf-8','replace')[:200]
    except urllib.error.HTTPError as e:
        return False, e.read().decode('utf-8','replace')[:200]
    except Exception as e:
        return False, f'{type(e).__name__}: {e}'[:200]

print('=== name resolution ===')
for n in CANDIDATE_NAMES:
    print(f'  {n:<32} -> {resolve(n)}')

print()
print('=== probe each resolved IP ===')
seen = set()
for n in CANDIDATE_NAMES:
    r = resolve(n)
    if isinstance(r, list):
        for ip in r:
            if ip in seen: continue
            seen.add(ip)
            for p in PORTS:
                url = f'http://{ip}:{p}'
                ok, body = probe(url)
                tag = '[PONG]' if ok else '[--- ]'
                print(f'  {tag} {url:<35}  {body}')
    else:
        print(f'  (skip) {n}: {r}')