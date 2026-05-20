from __future__ import annotations

import os
from typing import Any

from .http_retry import post_json
from .utils import extract_json_object

DASHSCOPE_URL = "https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions"


def observe_screen(
    image_b64: str,
    *,
    model: str,
    game_name: str,
    api_key: str | None = None,
) -> dict[str, Any]:
    key = (api_key or os.environ.get("DASHSCOPE_API_KEY") or "").strip()
    if not key:
        raise RuntimeError("未配置 DASHSCOPE_API_KEY")

    prompt = f"""你是游戏画面分析器。游戏：{game_name}。
根据这张全屏截图，只输出一个 JSON 对象（不要 markdown），字段：
- scene: 场景类型，如 explore/combat/dialog/menu/loading/unknown
- location_guess: 地点猜测，不确定写 unknown
- on_screen_text: 画面上重要文字列表（任务、对话、UI）
- player_status: 能看出的状态，如 hp/mana/debuffs，看不出则空对象
- visible_objectives: 当前可见目标
- notable: 值得记住的要点列表
- confidence: 0~1
"""

    body = {
        "model": model,
        "messages": [
            {
                "role": "user",
                "content": [
                    {"type": "text", "text": prompt},
                    {
                        "type": "image_url",
                        "image_url": {
                            "url": f"data:image/jpeg;base64,{image_b64}",
                        },
                    },
                ],
            }
        ],
        "temperature": 0.2,
    }

    data = post_json(
        DASHSCOPE_URL,
        body,
        {"Authorization": f"Bearer {key}"},
        service_name="通义 VLM",
    )
    text = data["choices"][0]["message"]["content"]
    parsed = extract_json_object(text)
    if parsed:
        return parsed
    return {"scene": "unknown", "raw_text": text, "confidence": 0.3}
