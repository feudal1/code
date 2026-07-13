"""用 matplotlib 渲染方管插槽几何可视化 PNG（不依赖 cairo）"""
import json
import math
import os
import tempfile
import matplotlib
matplotlib.use('Agg')
import matplotlib.pyplot as plt
from matplotlib import rcParams
# Windows 上的中文字体
rcParams['font.sans-serif'] = ['Microsoft YaHei', 'SimHei', 'DejaVu Sans']
rcParams['axes.unicode_minus'] = False
from matplotlib.patches import Polygon, Circle, Rectangle
from matplotlib.lines import Line2D

# 优先读 %TEMP%/slot_visualization.json（插件真实输出），找不到再用示例
temp_json = os.path.join(tempfile.gettempdir(), "slot_visualization.json")
if os.path.exists(temp_json):
    with open(temp_json, "r", encoding="utf-8-sig") as f:
        DATA = json.load(f)
    print(f"读取真实数据: {temp_json}")
    # 兼容旧格式（list of points），转成 segments
    def to_segs(items):
        if not items:
            return []
        if isinstance(items[0], dict) and "p0" in items[0]:
            return items
        if isinstance(items[0], list):
            # 旧格式: list of [x,y,z] — 4 个角按 [c0→c1→c2→c3→c0] 连
            segs = []
            for i in range(len(items)):
                a, b = items[i], items[(i + 1) % len(items)]
                segs.append({"p0": a, "p1": b})
            return segs
        return items
    for key in ("patchFaceA", "patchFaceB", "slotRectA", "slotRectB"):
        DATA[key] = to_segs(DATA[key])
    # 计算 2 个 registration 矩形（b1+a1 顶部、a7+b7 底部）+ 中间插槽
    # 2mm 边 a1/b1 在 X=±5，2mm 边 a7/b7 也在 X=±5
    # 所以 registration 矩形 = 10mm 宽（X 跨过 gap）× 2mm 高
    def compute_registration_rects(segsA, segsB):
        # 找 patch A 和 patch B 的 2mm 边（按 Z 配对）
        def find_short_z(segs):
            pairs = []
            for s in segs:
                z0, z1 = s["p0"][2], s["p1"][2]
                length = math.hypot(s["p1"][0] - s["p0"][0], z1 - z0)
                if abs(length - 2.0) < 0.1:
                    pairs.append((min(z0, z1), max(z0, z1)))
            pairs.sort()
            return pairs
        zA = find_short_z(segsA)
        zB = find_short_z(segsB)
        if len(zA) < 2 or len(zB) < 2:
            return None
        # 顶部 registration 矩形 = a1+b1（Z=[top_lo, top_hi]），X 跨两个 patch 间隙
        top_lo = min(zA[0][0], zB[0][0])
        top_hi = max(zA[0][1], zB[0][1])
        # 底部 registration 矩形 = a7+b7（Z=[bot_lo, bot_hi]）
        bot_lo = min(zA[-1][0], zB[-1][0])
        bot_hi = max(zA[-1][1], zB[-1][1])
        # 中间 = 顶部 registration 底部到底部 registration 顶部
        # X 范围 = 两个 patch 的 X 间隙（a1 在 X=4.999, b1 在 X=-5.001）
        xmin = -5.001
        xmax = 4.999
        top = {"xmin": xmin, "xmax": xmax, "zmin": top_lo, "zmax": top_hi, "label": "顶reg"}
        bot = {"xmin": xmin, "xmax": xmax, "zmin": bot_lo, "zmax": bot_hi, "label": "底reg"}
        middle = {"xmin": xmin, "xmax": xmax, "zmin": top_hi, "zmax": bot_lo, "label": "slot中间"}
        return [top, middle, bot]
    DATA["regRects"] = compute_registration_rects(DATA["patchFaceA"], DATA["patchFaceB"])
else:
    print(f"未找到 {temp_json}，用占位示例")
    DATA = {
        "patchFaceA": [
            [17.300, -20.300, -456.200],
            [17.300, -20.300, -450.200],
            [23.300, -20.300, -450.200],
            [23.300, -20.300, -456.200]
        ],
        "patchFaceB": [
            [-23.300, -20.300, -462.500],
            [-23.300, -20.300, -456.500],
            [-17.300, -20.300, -456.500],
            [-17.300, -20.300, -462.500]
        ],
        "slotRectA": [
            [19.300, -20.000, -458.200],
            [21.300, -20.000, -458.200],
            [21.300, -20.000, -448.200],
            [19.300, -20.000, -448.200]
        ],
        "slotRectB": [
            [-21.300, -20.000, -464.500],
            [-19.300, -20.000, -464.500],
            [-19.300, -20.000, -454.500],
            [-21.300, -20.000, -454.500]
        ]
    }
    DATA["slotRegionA"] = {"xmin": 17.3, "xmax": 23.3, "zmin": -456.2, "zmax": -450.2}
    DATA["slotRegionB"] = {"xmin": -23.3, "xmax": -17.3, "zmin": -462.5, "zmax": -456.5}
    DATA["regRects"] = [
        {"xmin": -5.0, "xmax": 5.0, "zmin": -456.2, "zmax": -454.2, "label": "顶reg(占位)"},
        {"xmin": -5.0, "xmax": 5.0, "zmin": -454.2, "zmax": -452.2, "label": "slot中间(占位)"},
        {"xmin": -5.0, "xmax": 5.0, "zmin": -452.2, "zmax": -450.2, "label": "底reg(占位)"}
    ]

def project(pts):
    return [(p[0], p[2]) for p in pts]

def p2(s):
    """segment dict {p0:[x,y,z], p1:[x,y,z]} → (x0, z0, x1, z1)"""
    return (s["p0"][0], s["p0"][2], s["p1"][0], s["p1"][2])

def sort_ccw(pts2d):
    cx = sum(p[0] for p in pts2d) / len(pts2d)
    cz = sum(p[1] for p in pts2d) / len(pts2d)
    return sorted(pts2d, key=lambda p: math.atan2(p[1] - cz, p[0] - cx))

def draw_segments(ax, segs, color, label_prefix, lw=1.6, ms=5):
    """按 segment 列表的原始顺序画线（不排序不猜测），每条线带编号 + 长度"""
    for i, s in enumerate(segs):
        x0, z0, x1, z1 = p2(s)
        # 画线
        ax.plot([x0, x1], [z0, z1], color=color, linewidth=lw, zorder=3)
        # 头尾圆点
        ax.plot(x0, z0, 'o', color=color, markerfacecolor='white',
                markeredgewidth=1.2, markersize=ms, zorder=4)
        ax.plot(x1, z1, 'o', color=color, markerfacecolor='white',
                markeredgewidth=1.2, markersize=ms, zorder=4)
        # 边长度 + 编号
        dx, dz = x1 - x0, z1 - z0
        length = math.hypot(dx, dz)
        # 中点 + 垂直偏移
        mx, mz = (x0 + x1) / 2, (z0 + z1) / 2
        # 边法向（逆时针旋转 90°）
        nx, nz = -dz, dx
        nl = math.hypot(nx, nz) or 1
        nx, nz = nx / nl, nz / nl
        ox, oz = mx + nx * 1.0, mz + nz * 1.0
        ax.annotate(f"{label_prefix}{i+1} L={length:.2f}mm",
                    (ox, oz), textcoords="offset points", xytext=(0, 0),
                    ha='center', va='center', fontsize=8, fontweight='bold',
                    color=color, zorder=5,
                    bbox=dict(boxstyle="round,pad=0.15", facecolor='white',
                              edgecolor='none', alpha=0.85))

def draw_polygon(ax, pts2d, color, label_prefix, lw=2.0, ms=7, with_center=True):
    pts2d = sort_ccw(pts2d)
    closed = pts2d + [pts2d[0]]
    xs, zs = zip(*closed)
    ax.plot(xs, zs, color=color, linewidth=lw, zorder=3)
    for i, (x, z) in enumerate(pts2d):
        ax.plot(x, z, 'o', color=color, markerfacecolor='white',
                markeredgewidth=1.5, markersize=ms, zorder=4)
        ax.annotate(f"{label_prefix}{i+1}", (x, z),
                    textcoords="offset points", xytext=(0, 0),
                    ha='center', va='center', fontsize=10, fontweight='bold',
                    color=color, zorder=5)
    # 4 条边长度标签
    cx = sum(p[0] for p in pts2d) / len(pts2d)
    cz = sum(p[1] for p in pts2d) / len(pts2d)
    n = len(pts2d)
    for i in range(n):
        a, b = pts2d[i], pts2d[(i + 1) % n]
        mx, mz = (a[0] + b[0]) / 2, (a[1] + b[1]) / 2
        dx, dz = b[0] - a[0], b[1] - a[1]
        length = math.hypot(dx, dz)
        # 边法向外（背离重心）
        nx, nz = -dz, dx
        nl = math.hypot(nx, nz) or 1
        nx, nz = nx / nl, nz / nl
        if (a[0] - cx) * nx + (a[1] - cz) * nz > 0:
            nx, nz = -nx, -nz
        ox, oz = mx + nx * 1.2, mz + nz * 1.2
        ax.annotate(f"L={length:.2f}mm", (ox, oz),
                    textcoords="offset points", xytext=(0, 0),
                    ha='center', va='center', fontsize=8, fontweight='bold',
                    color=color, zorder=5,
                    bbox=dict(boxstyle="round,pad=0.15", facecolor='white',
                              edgecolor='none', alpha=0.85))
    return cx, cz

def draw_slot(ax, pts2d, color, label_prefix, lw=2.0, ms=6):
    closed = pts2d + [pts2d[0]]
    xs, zs = zip(*closed)
    ax.plot(xs, zs, color=color, linewidth=lw, zorder=3)
    for i, (x, z) in enumerate(pts2d):
        ax.plot(x, z, 'o', color=color, markerfacecolor='white',
                markeredgewidth=1.5, markersize=ms, zorder=4)
        ax.annotate(f"{label_prefix}{i+1}", (x, z),
                    textcoords="offset points", xytext=(0, 0),
                    ha='center', va='center', fontsize=10, fontweight='bold',
                    color=color, zorder=5)
    # 4 条边长度标签
    cx = sum(p[0] for p in pts2d) / len(pts2d)
    cz = sum(p[1] for p in pts2d) / len(pts2d)
    n = len(pts2d)
    for i in range(n):
        a, b = pts2d[i], pts2d[(i + 1) % n]
        mx, mz = (a[0] + b[0]) / 2, (a[1] + b[1]) / 2
        dx, dz = b[0] - a[0], b[1] - a[1]
        length = math.hypot(dx, dz)
        nx, nz = -dz, dx
        nl = math.hypot(nx, nz) or 1
        nx, nz = nx / nl, nz / nl
        if (a[0] - cx) * nx + (a[1] - cz) * nz > 0:
            nx, nz = -nx, -nz
        ox, oz = mx + nx * 1.0, mz + nz * 1.0
        ax.annotate(f"L={length:.2f}mm", (ox, oz),
                    textcoords="offset points", xytext=(0, 0),
                    ha='center', va='center', fontsize=8, fontweight='bold',
                    color=color, zorder=5,
                    bbox=dict(boxstyle="round,pad=0.15", facecolor='white',
                              edgecolor='none', alpha=0.85))

# 创建图
fig, ax = plt.subplots(figsize=(11, 8.5), dpi=130)
fig.patch.set_facecolor('#fafafa')
ax.set_facecolor('white')

# 画 patch face A（按实际边段，原始顺序）
draw_segments(ax, DATA["patchFaceA"], "#d62728", "A")

# 画 patch face B
draw_segments(ax, DATA["patchFaceB"], "#d62728", "B")

# 画 slot A
draw_segments(ax, DATA["slotRectA"], "#1f77b4", "a")

# 画 slot B
draw_segments(ax, DATA["slotRectB"], "#1f77b4", "b")

# 画"中间矩形"（实际插槽位置 = patch face 主矩形）— 绿色虚线
def draw_region(ax, region, color, label):
    if not region:
        return
    x0, x1 = region["xmin"], region["xmax"]
    z0, z1 = region["zmin"], region["zmax"]
    rx = [x0, x1, x1, x0, x0]
    rz = [z0, z0, z1, z1, z0]
    ax.plot(rx, rz, color=color, linewidth=1.5, linestyle='--',
            alpha=0.85, zorder=2)
    # 中心标
    cx, cz = (x0 + x1) / 2, (z0 + z1) / 2
    w, h = x1 - x0, z1 - z0
    ax.annotate(f"{label} {w:.1f}×{h:.1f}mm\n({cx:.1f},{cz:.1f})", (cx, cz),
                textcoords="offset points", xytext=(0, 0),
                ha='center', va='center', fontsize=10, fontweight='bold',
                color=color, zorder=6,
                bbox=dict(boxstyle="round,pad=0.3", facecolor='#eaffea',
                          edgecolor=color, alpha=0.9))

draw_region(ax, DATA.get("slotRegionA"), "#2ca02c", "中间A")
draw_region(ax, DATA.get("slotRegionB"), "#2ca02c", "中间B")

# 画 2 个 registration 矩形（紫，不要中间）
def draw_reg_rects(ax, rects):
    if not rects:
        return
    for region in rects:
        # 跳过中间
        if "slot" in region.get("label", "").lower() or "中间" in region.get("label", ""):
            continue
        x0, x1 = region["xmin"], region["xmax"]
        z0, z1 = region["zmin"], region["zmax"]
        rx = [x0, x1, x1, x0, x0]
        rz = [z0, z0, z1, z1, z0]
        color = "#9467bd"
        ax.plot(rx, rz, color=color, linewidth=1.6, linestyle='--', alpha=0.9, zorder=2)
        cx, cz = (x0 + x1) / 2, (z0 + z1) / 2
        w, h = x1 - x0, z1 - z0
        ax.annotate(f"{region.get('label', '')}\n{w:.1f}×{h:.1f}", (cx, cz),
                    textcoords="offset points", xytext=(0, 0),
                    ha='center', va='center', fontsize=8, fontweight='bold',
                    color=color, zorder=6,
                    bbox=dict(boxstyle="round,pad=0.2", facecolor='white',
                              edgecolor=color, alpha=0.9))

draw_reg_rects(ax, DATA.get("regRects"))

# 画 patchA 中心到 slotA 中心的连线（说明两者位置关系）
# 旧代码遗留，已用 draw_segments 替代 — 删除无用引用

# 轴标签
all_x, all_z = [], []
for key in ("patchFaceA", "patchFaceB", "slotRectA", "slotRectB"):
    for s in DATA[key]:
        for k in ("p0", "p1"):
            all_x.append(s[k][0]); all_z.append(s[k][2])
ax.set_xlim(min(all_x) - 4, max(all_x) + 4)
ax.set_ylim(min(all_z) - 4, max(all_z) + 4)

# 原点
ax.axhline(y=0, color='gray', linestyle=':', linewidth=0.4, alpha=0.3)
ax.axvline(x=0, color='gray', linestyle=':', linewidth=0.4, alpha=0.3)

# 网格
ax.grid(True, which='major', linestyle='-', linewidth=0.3, color='#ddd', alpha=0.7)
ax.set_axisbelow(True)

# 轴标签
ax.set_xlabel("X (mm) — 方管长向", fontsize=11)
ax.set_ylabel("Z (mm) — 截面短边", fontsize=11)

# 图例
legend_elements = [
    Line2D([0], [0], color='#d62728', lw=2, label='patch face A 原始切口 (工具)'),
    Line2D([0], [0], color='#d62728', lw=2, label='patch face B 原始切口 (工具)'),
    Line2D([0], [0], color='#1f77b4', lw=2, label='slot 矩形 A (宿主)'),
    Line2D([0], [0], color='#1f77b4', lw=2, label='slot 矩形 B (宿主)'),
    Line2D([0], [0], marker='o', color='w', markerfacecolor='white',
           markeredgecolor='#d62728', markersize=8, label='A1-A4, B1-B4 patch 顶点'),
    Line2D([0], [0], marker='o', color='w', markerfacecolor='white',
           markeredgecolor='#1f77b4', markersize=8, label='a1-a4, b1-b4 slot 顶点'),
]
ax.legend(handles=legend_elements, loc='lower right', fontsize=9, framealpha=0.95)

# 标题
ax.set_title("方管插槽几何可视化\n红=工具原切口 patch face (6×6mm), 蓝=我画的 slot 矩形 (10×2mm), 标号按绘制顺序",
             fontsize=12, fontweight='bold', pad=12)

# 比例 1:1
ax.set_aspect('equal')

# 在角点旁加坐标（便于对比）
def annotate_coord(ax, x, z, color, offset=(5, 5)):
    ax.annotate(f"({x:.1f},{z:.1f})", (x, z),
                textcoords="offset points", xytext=offset,
                fontsize=7, color=color, alpha=0.7)

# 角点坐标（从 segment 抽 p0/p1，跳过重复点）
def collect_unique_pts(segs):
    seen = set()
    out = []
    for s in segs:
        for k in ("p0", "p1"):
            x, z = round(s[k][0], 3), round(s[k][2], 3)
            if (x, z) not in seen:
                seen.add((x, z))
                out.append((x, z))
    return out

for x, z in collect_unique_pts(DATA["patchFaceA"]):
    annotate_coord(ax, x, z, "#d62728", offset=(8, -8))
for x, z in collect_unique_pts(DATA["patchFaceB"]):
    annotate_coord(ax, x, z, "#d62728", offset=(-30, -10))
for x, z in collect_unique_pts(DATA["slotRectA"]):
    annotate_coord(ax, x, z, "#1f77b4", offset=(8, 5))
for x, z in collect_unique_pts(DATA["slotRectB"]):
    annotate_coord(ax, x, z, "#1f77b4", offset=(-30, 5))

plt.tight_layout()
out_png = r"E:\code\code\slot_visualization.png"
plt.savefig(out_png, dpi=130, bbox_inches='tight', facecolor='#fafafa')
print(f"PNG 写入: {out_png}")
