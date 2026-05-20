from __future__ import annotations

import base64
import io
from typing import Tuple

from PIL import Image


def capture_screen_jpeg_base64(
    max_width: int = 1280,
    jpeg_quality: int = 85,
) -> Tuple[str, int, int]:
    """全屏截图，缩放后返回 (base64, width, height)。"""
    import pyautogui

    img = pyautogui.screenshot()
    w, h = img.size
    if w > max_width:
        ratio = max_width / w
        img = img.resize((max_width, int(h * ratio)), Image.Resampling.LANCZOS)
        w, h = img.size

    buf = io.BytesIO()
    img.convert("RGB").save(buf, format="JPEG", quality=jpeg_quality, optimize=True)
    b64 = base64.b64encode(buf.getvalue()).decode("ascii")
    return b64, w, h
