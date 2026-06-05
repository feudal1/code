#!/usr/bin/env python3
"""CLIP 图像向量（供 chat-proxy / Node 子进程调用）。

用法:
  python clip_embed.py --image-path /path/to/img.png

stdout: {"embedding": [float, ...], "dim": N}
"""
from __future__ import annotations

import argparse
import json
import sys


def embed_image(path: str) -> list[float]:
    from PIL import Image

    try:
        import torch
        import open_clip
    except ImportError as e:
        raise RuntimeError(
            "需要安装 torch 与 open-clip-torch：pip install torch open-clip-torch Pillow"
        ) from e

    device = "cuda" if torch.cuda.is_available() else "cpu"
    model, _, preprocess = open_clip.create_model_and_transforms(
        "ViT-B-32", pretrained="openai"
    )
    model = model.to(device)
    model.eval()

    image = preprocess(Image.open(path).convert("RGB")).unsqueeze(0).to(device)
    with torch.no_grad():
        features = model.encode_image(image)
        features = features / features.norm(dim=-1, keepdim=True)
    vec = features.squeeze(0).cpu().tolist()
    return [float(x) for x in vec]


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--image-path", required=True)
    args = parser.parse_args()
    try:
        embedding = embed_image(args.image_path)
        print(json.dumps({"embedding": embedding, "dim": len(embedding)}, ensure_ascii=False))
        return 0
    except Exception as e:
        print(json.dumps({"error": str(e)}, ensure_ascii=False), file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
