# -*- coding: utf-8 -*-
"""
通过 SW 插件的 HTTP 桥，把活动文档里：
  1) 全局变量 DIM_NAME（默认 "中心距"）写为 VALUE_MM
  2) 遍历所有特征尺寸，凡 dim.Name == DIM_NAME 的，统一改为 VALUE_MM

VM / 宿主同时开了 127.0.0.1:8789？脚本会：
  1) 探测所有候选端点（127.0.0.1 + 环境变量 MY_C_SW_BRIDGE_ENDPOINTS）
  2) 用 ping 找出能连的
  3) 读出每个端点的活动文档，挑一个
  4) 对它执行改值

用法示例：
  python _tmp_scripts\set_dims_by_name.py                     # 自动选第一个可达
  python _tmp_scripts\set_dims_by_name.py --target 滚筒固定梁   # 选活动文档含"滚筒固定梁"的那个
  python _tmp_scripts\set_dims_by_name.py --endpoint 192.168.1.20:8789   # 强制指定
  $env:MY_C_SW_BRIDGE_ENDPOINTS="192.168.1.20:8789,192.168.1.21:8789"
  python _tmp_scripts\set_dims_by_name.py --target 滚筒固定梁

要换别的尺寸/值，编辑顶部 DIM_NAME / VALUE_MM。
"""
import json, urllib.request, urllib.error, sys, os, argparse, socket

DEFAULT_PORT = 8789
PING_TIMEOUT = 1.5     # 秒
READ_TIMEOUT = 30.0    # 秒

# ▼▼▼ 改这里复用
DIM_NAME = '中心距'
VALUE_MM = 120.0
# ▲▲▲


# ────────────── 端点候选 ──────────────

def candidate_endpoints():
    """收集候选 (host, port)。始终含 127.0.0.1，否则按 env / --endpoint。"""
    s = set()
    s.add(('127.0.0.1', DEFAULT_PORT))
    env = (os.environ.get('MY_C_SW_BRIDGE_ENDPOINTS') or '').strip()
    if env:
        for tok in env.replace(';', ',').split(','):
            tok = tok.strip()
            if not tok:
                continue
            host, _, port = tok.partition(':')
            if not host:
                continue
            if not port:
                port = str(DEFAULT_PORT)
            try:
                p = int(port)
            except ValueError:
                continue
            if not (0 < p < 65536):
                continue
            # 把 host:port 规范成 (host, port)；域名也允许，探测时再 resolve
            s.add((host, p))
    return sorted(s, key=lambda hp: (hp[0] != '127.0.0.1', hp))


# ────────────── 桥接通信 ──────────────

def call_url(url, payload, timeout):
    body = json.dumps(payload, ensure_ascii=False).encode('utf-8')
    req = urllib.request.Request(
        url, data=body,
        headers={'Content-Type': 'application/json; charset=utf-8'})
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        return json.loads(resp.read().decode('utf-8'))


def call_tool(url, tool_name, arguments=None, timeout=READ_TIMEOUT):
    return call_url(url, {
        'action': 'call_tool',
        'toolName': tool_name,
        'arguments': arguments or {},
    }, timeout)


def ping(url, timeout=PING_TIMEOUT):
    try:
        r = call_url(url, {'action': 'ping'}, timeout)
        return bool(r and r.get('success'))
    except (urllib.error.URLError, socket.timeout, ConnectionRefusedError, OSError):
        return False


def active_doc(url, timeout=READ_TIMEOUT):
    """读活动文档路径；任何错误返回 None。"""
    try:
        r = call_tool(url, 'ai_get_active_assembly_name', timeout=timeout)
        if r.get('success'):
            return r.get('activeDocumentPath') or r.get('activeDocumentFileName') or ''
    except Exception:
        pass
    return None


# ────────────── 端点发现 / 挑选 ──────────────

def discover(endpoints):
    """对每个候选 ping 一遍，得到 [{host, port, alive, doc}]"""
    results = []
    for host, port in endpoints:
        url = f'http://{host}:{port}/api/sw-command-bridge'
        alive = ping(url)
        doc = active_doc(url) if alive else None
        results.append({'host': host, 'port': port, 'url': url,
                        'alive': alive, 'active_doc': doc})
    return results


def pick_endpoint(results, target_substr):
    """根据 --target 子串过滤；不传则返回第一个 alive 的 endpoint dict 或 None。"""
    alive = [r for r in results if r['alive']]
    if not alive:
        return None, []
    if not target_substr:
        return alive[0], alive
    target = target_substr.lower()
    matches = [r for r in alive
               if (r['active_doc'] or '').lower().find(target) >= 0]
    if len(matches) == 1:
        return matches[0], alive
    return None, alive  # 多匹配 / 0 匹配都不擅自挑


# ────────────── 主流程 ──────────────

def step_set_equation(url):
    print(f'    [1/2] 写方程式: "{DIM_NAME}" = {VALUE_MM} mm')
    r = call_tool(url, 'ai_create_equation', {
        'variableName': DIM_NAME,
        'expression': str(VALUE_MM),
        'applyNow': True,
    })
    if r.get('success'):
        print(f'          ok — {r.get("message", "")}')
        return True
    msg = r.get('message', '')
    print(f'          跳过（方程式未生效）: {msg}')
    return False


def step_set_dim_values(url):
    print(f'    [2/2] 读所有特征尺寸，过滤 dim.Name == "{DIM_NAME}" ...')
    r = call_tool(url, 'ai_read_all_feature_dimensions', {})
    if not r.get('success'):
        print(f'          失败: {r.get("message")}')
        return 0, 0
    dims = r.get('featureDimensions') or []
    print(f'          共 {len(dims)} 条')
    matched = [d for d in dims if (d.get('dimensionName') or '').strip() == DIM_NAME]
    if not matched:
        print(f'          没找到 dim.Name == "{DIM_NAME}" 的尺寸。')
        return 0, 0

    print(f'          匹配 {len(matched)} 个，开始改值 → {VALUE_MM} mm:')
    ok = 0
    for d in matched:
        full = d['dimensionFullName']
        old = d.get('valueMm')
        print(f'          - {full}  (当前 {old} mm)')
        sr = call_tool(url, 'set_dimension_value', {
            'dimensionFullName': full,
            'valueMm': VALUE_MM,
            'applyNow': True,
        })
        if sr.get('success'):
            print(f'              ok: {sr.get("message", "")}')
            ok += 1
        else:
            print(f'              失败: {sr.get("message", "")}')
    return ok, len(matched)


def main():
    ap = argparse.ArgumentParser(description='Set SW dimensions by display name.')
    ap.add_argument('--endpoint', help='强制指定一个端点 host:port')
    ap.add_argument('--target', help='活动文档路径中要包含的子串（筛端点用）')
    args = ap.parse_args()

    print(f'插件端口默认: {DEFAULT_PORT}')
    env = os.environ.get('MY_C_SW_BRIDGE_ENDPOINTS')
    if env:
        print(f'环境变量候选: {env}')
    print()

    # 候选列表
    if args.endpoint:
        host, _, port = args.endpoint.partition(':')
        if not host:
            print(f'!! --endpoint 参数无效: {args.endpoint}')
            sys.exit(1)
        if not port:
            port = str(DEFAULT_PORT)
        eps = [(host, int(port))]
        print(f'使用 --endpoint 强制: {host}:{port}')
    else:
        eps = candidate_endpoints()

    print(f'发现端点（{len(eps)} 个），逐个 ping：')
    results = discover(eps)
    for r in results:
        flag = '✓' if r['alive'] else '✗'
        doc = r['active_doc'] or '-'
        print(f'  [{flag}] {r["host"]}:{r["port"]}  活动文档: {doc}')
    print()

    alive = [r for r in results if r['alive']]
    if not alive:
        print('!! 没有任何端点可达；检查 SW 是否开着、插件是否加载。')
        sys.exit(2)

    # 选目标
    chosen, all_alive = pick_endpoint(results, args.target)
    if chosen is None:
        print(f'!! --target "{args.target}" 匹配到 0 或多个端点；请显式 --endpoint 指定。')
        for r in all_alive:
            print(f'   可选: {r["host"]}:{r["port"]}  doc={r["active_doc"]}')
        sys.exit(3)

    print(f'选定端点: {chosen["host"]}:{chosen["port"]}')
    print(f'活动文档: {chosen["active_doc"]}')
    print(f'目标动作: 把 dim.Name == "{DIM_NAME}" 的尺寸值统一改成 {VALUE_MM} mm')
    print()

    url = chosen['url']
    eq_ok = step_set_equation(url)
    ok, total = step_set_dim_values(url)

    print()
    if eq_ok:
        print(f'[完成] 全局变量 "{DIM_NAME}" = {VALUE_MM} mm 已写入。')
    else:
        print(f'[完成] 全局变量 "{DIM_NAME}" 没写入（或不存在）；只看尺寸改值结果。')
    print(f'[完成] 直接设值 {ok}/{total} 个名为 "{DIM_NAME}" 的尺寸。')


if __name__ == '__main__':
    try:
        main()
    except urllib.error.URLError as ex:
        print(f'!! 网络异常: {ex}')
        sys.exit(2)
    except KeyboardInterrupt:
        print('!! 用户中断')
        sys.exit(130)
    except Exception as ex:
        print(f'!! 异常: {ex}')
        sys.exit(3)
