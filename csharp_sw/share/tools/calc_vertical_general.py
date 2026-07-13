"""
通用版：链节数 -> 底部链轮垂直距离
（calc_vertical_by_links.py 的弦长模型，支持任意中心距 / 齿数 / 节距）

用法:
  # 1) 命令行参数（推荐）
  python calc_vertical_general.py --a 82 --teeth 14 --links 48
  python calc_vertical_general.py --a 82 --teeth 14 --links-min 38 --links-max 58
  python calc_vertical_general.py --a 82 --teeth 14 --pitch 12.7   # 扫全部可用节数

  # 2) 直接 import
  from calc_vertical_general import calc
  print(calc(horizontal_center_distance_mm=82, teeth=14, num_links=48))

公式:
  L          = num_links * pitch
  arc_const  = teeth * pitch                       # 三链轮总包角 360° -> 弧长常量
  diag       = (L - a - arc_const) / 2
  h          = sqrt(diag^2 - (a/2)^2)

前提:
  - 两上链轮 + 一底部链轮（三链轮布置）
  - 链条为离散直线段（绕链轮形成多边形包络）
  - 链节距统一
"""
import argparse
import json
import math
from typing import Optional


def pitch_circle_diameter(pitch: float, teeth: int) -> float:
    """节圆直径 d = p / sin(pi/Z)"""
    return pitch / math.sin(math.pi / teeth)


def calc(
    horizontal_center_distance_mm: float,
    teeth: int,
    num_links: int,
    pitch: float = 12.7,
) -> dict:
    """单个节数 -> 垂直距离"""
    a = horizontal_center_distance_mm
    L = num_links * pitch
    arc_const = teeth * pitch
    remainder = L - a - arc_const
    if remainder <= 0:
        return {
            "chain_links": num_links,
            "chain_length_mm": round(L, 3),
            "ok": False,
            "reason": "L <= a + Z*p; chain too short to reach bottom sprocket",
            "vertical_distance_mm": None,
        }
    diag = remainder / 2.0
    h_sq = diag * diag - (a / 2.0) ** 2
    if h_sq <= 0:
        return {
            "chain_links": num_links,
            "chain_length_mm": round(L, 3),
            "diagonal_mm": round(diag, 3),
            "ok": False,
            "reason": "diag <= a/2; chain too short for vertical displacement",
            "vertical_distance_mm": None,
        }
    h = math.sqrt(h_sq)
    return {
        "chain_links": num_links,
        "chain_length_mm": round(L, 3),
        "horizontal_center_distance_mm": a,
        "pitch_mm": pitch,
        "teeth": teeth,
        "pitch_circle_diameter_mm": round(pitch_circle_diameter(pitch, teeth), 4),
        "arc_length_const_mm": round(arc_const, 3),
        "diagonal_mm": round(diag, 4),
        "vertical_distance_mm": round(h, 4),
        "ok": True,
    }


def scan_links(
    horizontal_center_distance_mm: float,
    teeth: int,
    links_min: int,
    links_max: int,
    pitch: float = 12.7,
) -> list:
    return [
        calc(horizontal_center_distance_mm, teeth, n, pitch)
        for n in range(links_min, links_max + 1)
    ]


def _print_table(rows: list) -> None:
    print("-" * 88)
    print(f"{'节数':<6}{'链长mm':<12}{'斜边mm':<12}{'垂直h mm':<14}{'状态'}")
    print("-" * 88)
    for r in rows:
        h = r.get("vertical_distance_mm")
        h_str = f"{h:<14.3f}" if h is not None else "(n/a)        "
        status = r.get("reason") or "OK"
        print(f"{r['chain_links']:<6}{r['chain_length_mm']:<12.2f}"
              f"{r.get('diagonal_mm', 0):<12.3f}{h_str}{status}")
    print("-" * 88)


def main() -> int:
    ap = argparse.ArgumentParser(description="链节数 -> 底部链轮垂直距离（弦长模型）")
    ap.add_argument("--a", type=float, default=None, help="两上链轮水平中心距 mm（必填）")
    ap.add_argument("--teeth", type=int, default=None, help="链轮齿数（必填）")
    ap.add_argument("--pitch", type=float, default=12.7, help="链条节距 mm（默认 12.7 = 08B）")
    ap.add_argument("--links", type=int, default=None, help="单个链节数（求该值的垂直距离）")
    ap.add_argument("--links-min", type=int, default=20, help="扫表起始节数（默认 20）")
    ap.add_argument("--links-max", type=int, default=80, help="扫表结束节数（默认 80）")
    ap.add_argument("--json", action="store_true", help="输出 JSON 到 stdout")
    args = ap.parse_args()

    if args.a is None or args.teeth is None:
        ap.error("必须指定 --a 和 --teeth")

    if args.links is not None:
        result = calc(args.a, args.teeth, args.links, args.pitch)
        if args.json:
            print(json.dumps(result, ensure_ascii=False, indent=2))
        else:
            print("=" * 60)
            print(f"a={args.a} mm, teeth={args.teeth}, pitch={args.pitch} mm")
            print(f"节圆直径 = {pitch_circle_diameter(args.pitch, args.teeth):.3f} mm")
            print(f"弧长常量 Z*p = {args.teeth * args.pitch:.1f} mm")
            print("=" * 60)
            print(json.dumps(result, ensure_ascii=False, indent=2))
        return 0 if result["ok"] else 2

    rows = scan_links(args.a, args.teeth, args.links_min, args.links_max, args.pitch)
    if args.json:
        print(json.dumps({
            "params": {
                "horizontal_center_distance_mm": args.a,
                "teeth": args.teeth,
                "pitch_mm": args.pitch,
                "pitch_circle_diameter_mm": round(
                    pitch_circle_diameter(args.pitch, args.teeth), 4),
                "arc_length_const_mm": round(args.teeth * args.pitch, 3),
            },
            "results": rows,
        }, ensure_ascii=False, indent=2))
    else:
        print("=" * 88)
        print(f"链节数 -> 垂直距离扫描表 (a={args.a} mm, teeth={args.teeth}, pitch={args.pitch} mm)")
        print(f"节圆直径 = {pitch_circle_diameter(args.pitch, args.teeth):.3f} mm, "
              f"弧长常量 = {args.teeth * args.pitch:.1f} mm")
        print("=" * 88)
        _print_table(rows)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())