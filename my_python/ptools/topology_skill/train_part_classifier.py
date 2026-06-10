#!/usr/bin/env python3
"""基于 WL 拓扑特征训练零件类别分类器（sklearn）。"""

from __future__ import annotations

import argparse
import json
import pickle
from pathlib import Path

from export_dataset import build_feature_rows, load_rows_from_export, load_rows_from_sqlite, merge_part_rows


def load_dataset(path: Path) -> tuple[list[dict], list[str]]:
    payload = json.loads(path.read_text(encoding="utf-8"))
    if "samples" in payload and "featureNames" in payload:
        return payload["samples"], payload["featureNames"]

    parts = payload if isinstance(payload, list) else payload.get("parts", [])
    dataset, feature_names = build_feature_rows(parts)
    return dataset, feature_names


def samples_to_matrix(samples: list[dict], feature_names: list[str]):
    import numpy as np

    x = []
    y = []
    for sample in samples:
        feats = sample.get("features") or {}
        x.append([float(feats.get(name, 0.0)) for name in feature_names])
        y.append(str(sample.get("label") or ""))
    return np.array(x, dtype=float), np.array(y)


def main() -> None:
    parser = argparse.ArgumentParser(description="训练零件类别分类器")
    parser.add_argument(
        "--dataset",
        type=Path,
        default=Path(__file__).resolve().parent / "data" / "part_category_dataset.json",
        help="export_dataset.py 生成的数据集",
    )
    parser.add_argument(
        "--model-out",
        type=Path,
        default=Path(__file__).resolve().parent / "models" / "part_category_classifier.pkl",
        help="输出模型 pickle",
    )
    parser.add_argument(
        "--meta-out",
        type=Path,
        default=Path(__file__).resolve().parent / "models" / "part_category_meta.json",
        help="输出特征名/标签 meta",
    )
    args = parser.parse_args()

    if not args.dataset.exists():
        raise SystemExit(f"数据集不存在：{args.dataset}，请先运行 export_dataset.py")

    samples, feature_names = load_dataset(args.dataset)
    labels = sorted({str(s.get("label") or "") for s in samples if s.get("label")})
    if len(samples) < 2:
        raise SystemExit("样本不足，无法训练")
    if len(labels) < 2:
        raise SystemExit("至少需要 2 个不同零件类别才能训练分类器")

    try:
        from sklearn.ensemble import RandomForestClassifier
        from sklearn.model_selection import cross_val_score
        from sklearn.pipeline import Pipeline
        from sklearn.preprocessing import StandardScaler
    except ImportError as exc:
        raise SystemExit("请先安装 scikit-learn：pip install scikit-learn") from exc

    x, y = samples_to_matrix(samples, feature_names)
    model = Pipeline(
        steps=[
            ("scaler", StandardScaler()),
            ("clf", RandomForestClassifier(n_estimators=200, random_state=42, class_weight="balanced")),
        ]
    )
    model.fit(x, y)

    cv_msg = ""
    if len(samples) >= 4 and len(set(y)) >= 2:
        scores = cross_val_score(model, x, y, cv=min(5, len(samples)), scoring="accuracy")
        cv_msg = f"，交叉验证 accuracy={scores.mean():.3f}±{scores.std():.3f}"

    args.model_out.parent.mkdir(parents=True, exist_ok=True)
    with args.model_out.open("wb") as f:
        pickle.dump({"model": model, "feature_names": feature_names}, f)

    meta = {
        "labels": labels,
        "featureNames": feature_names,
        "sampleCount": len(samples),
    }
    args.meta_out.write_text(json.dumps(meta, ensure_ascii=False, indent=2), encoding="utf-8")

    print(f"训练完成：{len(samples)} 样本，{len(labels)} 类 -> {args.model_out}{cv_msg}")


if __name__ == "__main__":
    main()
