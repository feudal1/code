# 全网段扫描 192.168.0.x 找 8789
import socket, urllib.request, urllib.error, concurrent.futures as cf

# 用 ICMP 同步唤起 ARP 邻居，再 TCP 试 8789/8787
def tcp_probe(ip, port, timeout=1.5):
    url = f'http://{ip}:{port}'
    try:
        req = urllib.request.Request(url, data=b'{"action":"ping"}',
                                     headers={'Content-Type':'application/json'}, method='POST')
        with urllib.request.urlopen(req, timeout=timeout) as r:
            return ip, port, 'PONG', r.read().decode('utf-8','replace')[:80]
    except urllib.error.HTTPError as e:
        return ip, port, f'HTTP{e.code}', e.read().decode('utf-8','replace')[:80]
    except Exception as e:
        return ip, port, 'CLOSED', ''  # 拒接/超时一律视为没人

print('=== ping 192.168.0.1..255 触发 ARP，再扫 8789/8787 ===')

# Step 1: ping 整段唤醒 ARP（并发 64）
def ping_one(ip):
    try:
        s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        s.settimeout(0.2)
        s.connect_ex((ip, 22))  # 探 SSH 端口，失败无所谓，只为 ARP
        s.close()
    except Exception:
        pass

with cf.ThreadPoolExecutor(max_workers=128) as ex:
    list(ex.map(ping_one, [f'192.168.0.{i}' for i in range(1, 255)]))

# Step 2: 拿 ARP 表里的可达 IP
import subprocess, re
out = subprocess.check_output(['arp', '-a'], text=True, encoding='gbk', errors='replace')
arp_ips = []
for m in re.finditer(r'(\d+\.\d+\.\d+\.\d+)\s+([0-9a-f-]{17})\s+(\w+)', out):
    ip, mac, kind = m.groups()
    if ip.startswith('192.168.0.') and kind == 'dynamic' and ip != '192.168.0.234':
        arp_ips.append(ip)
arp_ips = sorted(set(arp_ips))
print(f'ARP 活跃邻居: {arp_ips}')

# Step 3: 同时打 8789/8787
ports = [8789, 8787, 8790, 8791]
jobs = [(ip, p) for ip in arp_ips for p in ports]

# 同时也试 1..30 的常见固定 IP（宿主机可能是路由器/服务器静态地址）
extra = [f'192.168.0.{i}' for i in [1,2,3,5,10,20,50,100,200,250,254]]
for ip in extra:
    if ip != '192.168.0.234':
        for p in ports:
            jobs.append((ip, p))

print(f'=== 试 {len(jobs)} 端点 ===')
hits = []
with cf.ThreadPoolExecutor(max_workers=64) as ex:
    futs = [ex.submit(tcp_probe, ip, p) for ip, p in jobs]
    for f in cf.as_completed(futs):
        ip, port, status, body = f.result()
        if status in ('PONG',):
            print(f'  [PONG] {ip}:{port}  {body}')
            hits.append((ip, port))
        elif 'HTTP' in status:
            print(f'  [{status}] {ip}:{port}  {body}')

print()
print(f'=== summary: {len(hits)} SW bridge(s) found ===')
for ip, p in hits:
    print(f'  http://{ip}:{p}')