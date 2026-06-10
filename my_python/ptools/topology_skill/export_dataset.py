#!/usr/bin/env python3
"""从 topology_labels.db 或 AppData 导出的 JSON 生成零件分类训练数据集。"""

from __future__ import annotations

import argparse
import json
import os
import sqlite3
from collections import Counter
from pathlib import Path
from typing import Any


DEFAULT_DB = Path(r"E:\my_data\topology_labels.db")
DEFAULT_EXPORT = Path(os.environ.get("APPDATA", "")) / "SolidWorksAddinStudy" / "topology_training_export.json"
FUNCTIONAL_COMPONENT = "功能构件"
LEGACY_PART_CATEGORY = "零件类别"
BASE_PROFILE = "基础型材"
BASE_PROFILE_VALUES = {"方管", "管件", "钣金件", "钣金", "机加件"}


def _is_base_profile(label: str) -> bool:
    return label.strip() in BASE_PROFILE_VALUES


def load_rows_from_sqlite(db_path: Path) -> list[dict[str, Any]]:
    conn = sqlite3.connect(str(db_path))
    conn.row_factory = sqlite3.Row
    try:
        query = """
            SELECT p.id AS part_id,
                   p.part_name,
                   p.file_path,
                   ul.label_category,
                   ul.label_value,
                   b.id AS body_id,
                   wr.label_frequencies
            FROM parts p
            INNER JOIN bodies b ON b.part_id = p.id
            INNER JOIN user_labels ul ON ul.body_id = b.id
            LEFT JOIN wl_results wr ON wr.body_id = b.id AND wr.iteration = 0
            WHERE ul.label_category IN (?, ?, ?)
            ORDER BY p.part_name, b.id
        """
        rows = []
        for row in conn.execute(query, (FUNCTIONAL_COMPONENT, LEGACY_PART_CATEGORY, BASE_PROFILE)):
            label_category = row["label_category"] or ""
            label_value = str(row["label_value"] or "").strip()
            if label_category == LEGACY_PART_CATEGORY and _is_base_profile(label_value):
                continue
            if label_category == BASE_PROFILE:
                continue
            if not label_value:
                continue
            freq_raw = row["label_frequencies"] or "{}"
            try:
                freq = json.loads(freq_raw)
            except json.JSONDecodeError:
                freq = {}
            rows.append(
                {
                    "partId": row["part_id"],
                    "partName": row["part_name"],
                    "filePath": row["file_path"],
                    "partCategoryType": label_value,
                    "functionalComponentType": label_value,
                    "bodyId": row["body_id"],
                    "wlFrequencies": freq,
                }
            )
        return rows
    finally:
        conn.close()


def load_rows_from_export(export_path: Path) -> list[dict[str, Any]]:
    payload = json.loads(export_path.read_text(encoding="utf-8"))
    rows = []
    for item in payload.get("rows", []):
        label = str(
            item.get("functionalComponentType")
            or item.get("partCategoryType")
            or ""
        ).strip()
        if not label or _is_base_profile(label):
            continue
        freq_raw = item.get("wlFrequenciesJson") or item.get("wlFrequencies") or "{}"
        if isinstance(freq_raw, str):
            try:
                freq = json.loads(freq_raw)
            except json.JSONDecodeError:
                freq = {}
        else:
            freq = freq_raw or {}
        rows.append(
            {
                "partId": item.get("partId"),
                "partName": item.get("partName"),
                "filePath": item.get("filePath"),
                "partCategoryType": label,
                "functionalComponentType": label,
                "baseProfileType": item.get("baseProfileType") or "",
                "bodyId": item.get("bodyId"),
                "wlFrequencies": freq,
            }
        )
    return rows


def merge_part_rows(rows: list[dict[str, Any]]) -> list[dict[str, Any]]:
    grouped: dict[tuple[str, str], dict[str, Any]] = {}
    for row in rows:
        key = (str(row.get("partName") or ""), str(row.get("filePath") or ""))
        label = str(row.get("functionalComponentType") or row.get("partCategoryType") or "").strip()
        if not label or _is_base_profile(label):
            continue
        freq = row.get("wlFrequencies") or {}
        if not isinstance(freq, dict):
            continue
        if key not in grouped:
            grouped[key] = {
                "partName": key[0],
                "filePath": key[1],
                "partCategoryType": label,
                "functionalComponentType": label,
                "baseProfileType": row.get("baseProfileType") or "",
                "wlFrequencies": Counter(),
            }
        if row.get("baseProfileType"):
            grouped[key]["baseProfileType"] = row["baseProfileType"]
        grouped[key]["wlFrequencies"].update({str(k): int(v) for k, v in freq.items()})
    out = []
    for item in grouped.values():
        out.append(
            {
                "partName": item["partName"],
                "filePath": item["filePath"],
                "partCategoryType": item["partCategoryType"],
                "functionalComponentType": item["functionalComponentType"],
                "baseProfileType": item.get("baseProfileType") or "",
                "wlFrequencies": dict(item["wlFrequencies"]),
            }
        )
    return out


def build_feature_rows(parts: list[dict[str, Any]]) -> tuple[list[dict[str, Any]], list[str]]:
    vocab: set[str] = set()
    for part in parts:
        vocab.update((part.get("wlFrequencies") or {}).keys())
    feature_names = sorted(vocab)

    dataset = []
    for part in parts:
        freq = part.get("wlFrequencies") or {}
        total = sum(int(v) for v in freq.values()) or 1
        features = {name: float(freq.get(name, 0)) / total for name in feature_names}
        dataset.append(
            {
                "partName": part.get("partName"),
                "filePath": part.get("filePath"),
                "label": part.get("functionalComponentType") or part.get("partCategoryType"),
                "baseProfileType": part.get("baseProfileType") or "",
                "features": features,
            }
        )
    return dataset, feature_names


def main() -> None:
    parser = argparse.ArgumentParser(description="导出拓扑库功能构件训练数据集")
    parser.add_argument("--db", type=Path, default=DEFAULT_DB, help="topology_labels.db 路径")
    parser.add_argument("--export-json", type=Path, default=None, help="插件导出的 JSON（优先）")
    parser.add_argument(
        "--out",
        type=Path,
        default=Path(__file__).resolve().parent / "data" / "part_category_dataset.json",
        help="输出数据集 JSON",
    )
    args = parser.parse_args()

    rows: list[dict[str, Any]] = []
    if args.export_json and args.export_json.exists():
        rows = load_rows_from_export(args.export_json)
        source = str(args.export_json)
    elif DEFAULT_EXPORT.exists():
        rows = load_rows_from_export(DEFAULT_EXPORT)
        source = str(DEFAULT_EXPORT)
    elif args.db.exists():
        rows = load_rows_from_sqlite(args.db)
        source = str(args.db)
    else:
        raise SystemExit(f"找不到数据源：{args.export_json or DEFAULT_EXPORT} / {args.db}")

    parts = merge_part_rows(rows)
    if len(parts) < 2:
        raise SystemExit(f"标注样本不足（{len(parts)}），请先在配合模板页绑定功能构件并注册到拓扑库")

    dataset, feature_names = build_feature_rows(parts)
    labels = sorted({item["label"] for item in dataset})
    payload = {
        "source": source,
        "sampleCount": len(dataset),
        "labels": labels,
        "featureNames": feature_names,
        "samples": dataset,
    }

    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"已导出 {len(dataset)} 条样本，{len(labels)} 个功能构件类别 -> {args.out}")


if __name__ == "__main__":
    main()
