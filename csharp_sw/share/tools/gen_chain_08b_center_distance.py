"""Generate 08B roller chain center distance lookup (11/11 and 14/14, 60–200 mm)."""
import csv
import math
from pathlib import Path

PITCH_MM = 12.7  # 08B
A_MIN, A_MAX = 60, 200

CONFIGS = [
    ("11/11", 11, 11),
    ("14/14", 14, 14),
]


def center_mm(link_count: int, z1: int, z2: int) -> tuple[float, float] | None:
    term = 2 * link_count - z1 - z2
    inner = term**2 - 8 * ((z2 - z1) / math.pi) ** 2
    if inner < 0 or term < 0:
        return None
    pitches = (term + math.sqrt(inner)) / 8
    return round(pitches * PITCH_MM, 2), round(pitches, 3)


def min_links(z1: int, z2: int) -> int:
    """First link count with non-negative chain wrap term."""
    return max(2, int(math.ceil((z1 + z2) / 2)))


def main() -> None:
    rows: list[dict[str, object]] = []
    for label, z1, z2 in CONFIGS:
        for links in range(min_links(z1, z2), 200):
            result = center_mm(links, z1, z2)
            if result is None:
                continue
            a_mm, a_pitches = result
            if a_mm < A_MIN:
                continue
            if a_mm > A_MAX:
                break
            rows.append(
                {
                    "链型": "08B",
                    "配置": label,
                    "齿数_小轮": z1,
                    "齿数_大轮": z2,
                    "节数": links,
                    "中心距_mm": a_mm,
                    "中心距_节距": a_pitches,
                }
            )

    out = Path(__file__).resolve().parents[1] / "chain_08b_center_distance_60_200.csv"
    with out.open("w", newline="", encoding="utf-8-sig") as f:
        writer = csv.DictWriter(
            f,
            fieldnames=[
                "链型",
                "配置",
                "齿数_小轮",
                "齿数_大轮",
                "节数",
                "中心距_mm",
                "中心距_节距",
            ],
        )
        writer.writeheader()
        writer.writerows(rows)

    print(f"Wrote {len(rows)} rows -> {out}")


if __name__ == "__main__":
    main()
