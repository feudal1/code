# 扫 192.168.0.x 全段在 8789 上
import json, socket, urllib.request, urllib.error, concurrent.futures as cf, subprocess, re

def arp_neighbors():
    """从 arp -a 抓 192.168.0.x 邻居"""
    out = subprocess.check_output(['arp', '-a'], text=True, encoding='gbk', errors='replace')
    pat = re.compile(r'(\d+\.\d+\.\d+\.\d+)\s+([0-9a-f-]{17})\s+(\w+)')
    ips = []
    for m in pat.finditer(out):
        ip, mac, kind = m.groups()
        if ip.startswith('192.168.0.') and kind == 'dynamic':
            ips.append(ip)
    return sorted(set(ips))

def ping_one(ip, port=8789, timeout=2):
    url = f'http://{ip}:{port}'
    try:
        req = urllib.request.Request(url, data=b'{"action":"ping"}',
                                     headers={'Content-Type':'application/json'}, method='POST')
        with urllib.request.urlopen(req, timeout=timeout) as r:
            return ip, port, 'PONG', r.read().decode('utf-8','replace')[:120]
    except urllib.error.HTTPError as e:
        return ip, port, f'HTTP{e.code}', e.read().decode('utf-8','replace')[:120]
    except Exception as e:
        return ip, port, f'{type(e).__name__}', str(e)[:120]

neighbors = arp_neighbors()
print(f'=== ARP 192.168.0.x 邻居: {neighbors} ===')

# 邻居 + 网关 + 自身之外的常见地址
candidates = set(neighbors) | {'192.168.0.1', '192.168.0.2', '192.168.0.100', '192.168.0.254', '192.168.0.250'}
candidates.discard('192.168.0.234')  # 自己

ports = [8789, 8787, 8790, 8791]
jobs = [(ip, p) for ip in candidates for p in ports]
print(f'=== 探测 {len(jobs)} 端点 (4 端口 × {len(candidates)} IP) ===')

with cf.ThreadPoolExecutor(max_workers=16) as ex:
    futs = [ex.submit(ping_one, ip, p) for ip, p in jobs]
    for f in cf.as_completed(futs):
        ip, port, status, body = f.result()
        tag = '[PONG]' if status == 'PONG' else f'[{status[:5]:<5}]'
        print(f'  {tag} {ip}:{port}  {body}')