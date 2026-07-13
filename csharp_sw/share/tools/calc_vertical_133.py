"""
按 calc_vertical_by_links.py 的同一套公式（弦长模型），
将两上链轮水平中心距从 120 改为 133，重算链节数 -> 底部链轮垂直距离。

公式:
  L  = num_links * pitch
  arc_len_const = teeth * pitch
  remainder = L - a - arc_len_const
  diag     = remainder / 2
  h        = sqrt(diag^2 - (a/2)^2)
"""
import json
import math

A = 133.0          # 两上链轮水平中心距 mm（按用户要求）
PITCH = 12.7       # 08B 链条节距 mm
TEETH = 11
ARC_LEN = TEETH * PITCH   # 139.7 mm（常量）

half_a = A / 2.0
pitch_diameter = PITCH / math.sin(math.pi / TEETH)

results = []
for n in range(30, 80):
    L = n * PITCH
    remainder = L - A - ARC_LEN
    if remainder <= 0:
        continue
    diag = remainder / 2.0
    h_sq = diag * diag - half_a * half_a
    if h_sq <= 0:
        continue
    h = math.sqrt(h_sq)
    calc_L = A + 2 * diag + ARC_LEN
    err = abs(calc_L - L)
    results.append({
        "chain_links": n,
        "chain_length_mm": round(L, 2),
        "horizontal_center_distance_mm": A,
        "pitch_mm": PITCH,
        "teeth": TEETH,
        "pitch_circle_diameter_mm": round(pitch_diameter, 3),
        "arc_length_const_mm": round(ARC_LEN, 2),
        "diagonal_mm": round(diag, 3),
        "vertical_distance_mm": round(h, 3),
        "calc_length_mm": round(calc_L, 2),
        "error_mm": round(err, 3),
    })

# 重点：44 节
link44 = next(r for r in results if r["chain_links"] == 44)

print("=" * 80)
print(f"参数: a={A} mm, pitch={PITCH} mm, teeth={TEETH}, Z*p={ARC_LEN:.1f} mm (常量)")
print(f"节圆直径 = {pitch_diameter:.3f} mm")
print("=" * 80)
print(f"{'节数':<6}{'链长mm':<12}{'斜边mm':<12}{'垂直h mm':<12}{'备注'}")
print("-" * 80)
for r in results:
    tag = "  <-- 44节" if r["chain_links"] == 44 else ""
    print(f"{r['chain_links']:<6}{r['chain_length_mm']:<12.1f}"
          f"{r['diagonal_mm']:<12.3f}{r['vertical_distance_mm']:<12.3f}{tag}")

print()
print(">>> 44节 答案 <<<")
print(json.dumps(link44, ensure_ascii=False, indent=2))

# 保存
out_path = "Z:/csharp_sw/share/tools/chain_vertical_by_links_center133.json"
with open(out_path, "w", encoding="utf-8") as f:
    json.dump({
        "success": True,
        "model": "L = a + 2*sqrt((a/2)^2 + h^2) + Z*p  →  h = sqrt(((L-a-Z*p)/2)^2 - (a/2)^2)",
        "parameters": {
            "horizontal_center_distance_mm": A,
            "pitch_mm": PITCH,
            "teeth": TEETH,
            "pitch_circle_diameter_mm": round(pitch_diameter, 3),
            "arc_length_const_mm": round(ARC_LEN, 2),
        },
        "focus": link44,
        "results": results,
    }, f, ensure_ascii=False, indent=2)
print(f"\n全表已保存: {out_path}")