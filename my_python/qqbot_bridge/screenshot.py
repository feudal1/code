from __future__ import annotations

import time
from pathlib import Path

from PIL import ImageGrab


def capture_screen(path: Path, *, max_width: int, jpeg_quality: int) -> Path:
    """Capture exactly one desktop image for a QQ message."""
    path.parent.mkdir(parents=True, exist_ok=True)
    image = ImageGrab.grab(all_screens=True)
    if image.width > max_width:
        ratio = max_width / image.width
        image = image.resize((max_width, max(1, int(image.height * ratio))))
    image.convert("RGB").save(path, format="JPEG", quality=jpeg_quality, optimize=True)
    return path


def new_screenshot_path(directory: Path) -> Path:
    stamp = time.strftime("%Y%m%d_%H%M%S")
    return directory / f"qq_{stamp}_{time.time_ns() % 1_000_000:06d}.jpg"

