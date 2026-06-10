#!/usr/bin/env python3
"""使用训练好的零件类别分类器做推理。"""

from __future__ import annotations

import argparse
import json
import pickle
from pathlib import Path


def main() -> None:
    parser = argparse.ArgumentParser(description="零件类别分类推理")
    parser.add_argument(
        "--model",
        type=Path,
        default=Path(__file__).resolve().parent / "models" / "part_category_classifier.pkl",
    )
    parser.add_argument(
        "--features-json",
        type=Path,
        required=True,
        help="包含 features 字典的 JSON 文件",
    )
    args = parser.parse_args()

    with args.model.open("rb") as f:
        payload = pickle.load(f)
    model = payload["model"]
    feature_names = payload["feature_names"]

    sample = json.loads(args.features_json.read_text(encoding="utf-8"))
    feats = sample.get("features") or sample
    vector = [[float(feats.get(name, 0.0)) for name in feature_names]]
    pred = model.predict(vector)[0]
    proba = None
    if hasattr(model, "predict_proba"):
        probas = model.predict_proba(vector)[0]
        classes = list(model.classes_)
        proba = {cls: float(p) for cls, p in zip(classes, probas)}
    print(json.dumps({"prediction": str(pred), "probabilities": proba}, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
