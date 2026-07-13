# 从虚拟机连宿主机 SW 桥：扫 192.168.126.x 段里 8789 / 8787 / 8790 / 8791
import json, urllib.request, urllib.error, socket, concurrent.futures as cf

HOST_IP = '192.168.126.128'
PORTS = [8789, 8787, 8790, 8791, 8792, 8929, 8788]

# 同时跑 ping / get_plugin_host_info 两个接口确认是 SW 桥
def probe(target):
    url_base, port = target
    url = f'http://{url_base}:{port}'
    # 1) ping
    try:
        req = urllib.request.Request(url, data=b'{"action":"ping"}',
                                     headers={'Content-Type': 'application/json'}, method='POST')
        with urllib.request.urlopen(req, timeout=2) as r:
            ping_body = r.read().decode('utf-8', errors='replace')
        ping_ok = 'pong' in ping_body
    except Exception as e:
        return url, None, f'ping err: {e}'
    # 2) 试 get_plugin_host_info（只有 SW 桥有这个 action）
    try:
        req = urllib.request.Request(url, data=b'{"action":"get_plugin_host_info"}',
                                     headers={'Content-Type': 'application/json'}, method='POST')
        with urllib.request.urlopen(req, timeout=2) as r:
            info_body = r.read().decode('utf-8', errors='replace')
    except Exception as e:
        info_body = f'err: {e}'
    return url, ping_body, info_body

targets = [(HOST_IP, p) for p in PORTS]
# 顺便扫同段邻近 IP（DHCP 池可能是 .128~.254）
for last in range(1, 255):
    ip = f'192.168.126.{last}'
    if ip == HOST_IP: continue
    for p in (8789, 8787):
        targets.append((ip, p))

print(f'=== probing {len(targets)} endpoints (timeout=2s each) ===')
hits = []
def worker(t):
    u, ping_b, info_b = probe(t)
    if ping_b and 'pong' in ping_b:
        return (u, ping_b, info_b)
    return None

with cf.ThreadPoolExecutor(max_workers=24) as ex:
    for r in ex.map(worker, targets):
        if r:
            u, ping_b, info_b = r
            print(f'[PONG] {u}')
            print(f'       ping  -> {ping_b}')
            print(f'       info  -> {info_b[:240]}')
            hits.append((u, info_b))

print()
print(f'=== summary: {len(hits)} bridge(s) reachable ===')