"""Generate 08B chain center-distance lookup with arc-length vs nominal-arc split.

Extends `gen_chain_08b_center_distance.py` by also reporting the
"actual" (geometric) arc length that wraps the sprockets and the
resulting center-distance correction.

Columns (12):
  链型 / 配置 / 齿数_小轮 / 齿数_大轮 / 节数
  参数弧长_mm          = z * p                          (nominal = z 节链路近似)
  圆弧长_mm             = pi * p / sin(pi / z)            (节圆周长 = 实际包绕链轮的总弧长)
  弧长差_mm             = 圆弧长 - 参数弧长
  中心距_参数弧长_mm    = 用原 gen_chain_08b_center_distance.py 的反推公式
                           (Lp = 2(a/p) + (z1+z2)/2 + ((z2-z1)/(2*pi))^2 * (p/a))
  中心距_圆弧长_mm      = 中心距_参数弧长_mm - 弧长差_mm / 2
  中心距差_mm           = 中心距_参数弧长_mm - 中心距_圆弧长_mm
  中心距_节距_圆弧长    = 中心距_圆弧长_mm / p
"""
import argparse
import csv
import math
from pathlib import Path

PITCH_MM = 12.7
A_MIN, A_MAX = 60.0, 200.0

CONFIGS = [
    ("11/11", 11, 11),
    ("14/14", 14, 14),
]


def pitch_radius(z: int) -> float:
    return PITCH_MM / (2.0 * math.sin(math.pi / z))


def nominal_arc_mm(z: int) -> float:
    """Approximation: assume the chain wraps a sprocket in z pitches."""
    return z * PITCH_MM


def actual_arc_mm(z: int) -> float:
    """Geometric arc length: pitch-circle circumference = 2 * pi * R."""
    return 2.0 * math.pi * pitch_radius(z)  # = pi * p / sin(pi/z)


def center_mm_from_links(links: int, z1: int, z2: int) -> tuple[float, float] | None:
    """Inverse of the standard chain-length equation.

        Lp = 2*(a/p) + (z1+z2)/2 + ((z2-z1)/(2*pi))^2 * (p/a)

    Returns (a_mm, a_pitches) or None when no positive root exists.
    """
    term = 2 * links - z1 - z2
    inner = term ** 2 - 8 * ((z2 - z1) / math.pi) ** 2
    if inner < 0 or term < 0:
        return None
    pitches = (term + math.sqrt(inner)) / 8.0
    return round(pitches * PITCH_MM, 2), round(pitches, 3)


def min_links(z1: int, z2: int) -> int:
    return max(2, int(math.ceil((z1 + z2) / 2)))


def main(argv: list[str] | None = None) -> None:
    parser = argparse.ArgumentParser(
        description="Generate 08B chain center-distance lookup with arc-length split."
    )
    parser.add_argument(
        "--out",
        type=Path,
        default=None,
        help=(
            "Output CSV path. Default: <script_dir>/../08b节数和中心距表_圆弧长_gen.csv"
        ),
    )
    parser.add_argument(
        "--selftest",
        choices=["off", "csv", "values"],
        default="off",
        help=(
            "off = skip; csv = diff against the bundled original CSV in this "
            "directory's parent; values = print every generated row for visual "
            "comparison."
        ),
    )
    args = parser.parse_args(argv)

    rows: list[dict[str, object]] = []
    for label, z1, z2 in CONFIGS:
        nominal = round(nominal_arc_mm(z1), 2)
        actual = round(actual_arc_mm(z1), 4)
        arc_diff = round(actual - nominal, 4)
        half_diff = arc_diff / 2.0
        for links in range(min_links(z1, z2), 200):
            result = center_mm_from_links(links, z1, z2)
            if result is None:
                continue
            a_nominal_mm, a_nominal_pitches = result
            if a_nominal_mm < A_MIN:
                continue
            if a_nominal_mm > A_MAX:
                break
            a_actual_mm = round(a_nominal_mm - half_diff, 4)
            a_actual_pitches = round(a_actual_mm / PITCH_MM, 4)
            rows.append(
                {
                    "链型": "08B",
                    "配置": label,
                    "齿数_小轮": z1,
                    "齿数_大轮": z2,
                    "节数": links,
                    "参数弧长_mm": nominal,
                    "圆弧长_mm": actual,
                    "弧长差_mm": arc_diff,
                    "中心距_参数弧长_mm": a_nominal_mm,
                    "中心距_圆弧长_mm": a_actual_mm,
                    "中心距差_mm": round(half_diff, 4),
                    "中心距_节距_圆弧长": a_actual_pitches,
                }
            )

    out = (
        args.out
        if args.out is not None
        else Path(__file__).resolve().parents[1]
        / "08b节数和中心距表_圆弧长_gen.csv"
    )
    out.parent.mkdir(parents=True, exist_ok=True)
    with out.open("w", newline="", encoding="utf-8-sig") as f:
        writer = csv.DictWriter(
            f,
            fieldnames=[
                "链型",
                "配置",
                "齿数_小轮",
                "齿数_大轮",
                "节数",
                "参数弧长_mm",
                "圆弧长_mm",
                "弧长差_mm",
                "中心距_参数弧长_mm",
                "中心距_圆弧长_mm",
                "中心距差_mm",
                "中心距_节距_圆弧长",
            ],
        )
        writer.writeheader()
        writer.writerows(rows)

    print(f"Wrote {len(rows)} rows -> {out}")

    if args.selftest == "csv":
        ref = (
            Path(__file__).resolve().parents[1] / "08b节数和中心距表_圆弧长.csv"
        )
        if not ref.exists():
            print(f"SELFTEST: reference not found at {ref} (skipping)")
        else:
            import csv as _csv

            with ref.open(encoding="utf-8-sig") as fr:
                ref_rows = list(_csv.DictReader(fr))
            mismatches: list[str] = []
            if len(ref_rows) != len(rows):
                mismatches.append(
                    f"row count: got {len(rows)} vs ref {len(ref_rows)}"
                )
            else:
                numeric_cols = [
                    "参数弧长_mm",
                    "圆弧长_mm",
                    "弧长差_mm",
                    "中心距_参数弧长_mm",
                    "中心距_圆弧长_mm",
                    "中心距差_mm",
                    "中心距_节距_圆弧长",
                ]
                for i, (gen, ref) in enumerate(zip(rows, ref_rows), start=2):
                    for col in numeric_cols:
                        g = gen[col]
                        r = ref[col]
                        if abs(float(g) - float(r)) > 0.01:
                            mismatches.append(
                                f"line {i} col {col}: got {g} vs ref {r}"
                            )
                            if len(mismatches) > 20:
                                break
                    if len(mismatches) > 20:
                        break
            if mismatches:
                print("SELFTEST FAIL:")
                for m in mismatches:
                    print(f"  {m}")
            else:
                print("SELFTEST OK: all numeric columns match the reference CSV.")
    elif args.selftest == "values":
        print(f"SELFTEST: {len(rows)} generated rows")
        for row in rows:
            print(
                "  "
                + ", ".join(f"{k}={row[k]}" for k in rows[0].keys())
            )


if __name__ == "__main__":
    main()
