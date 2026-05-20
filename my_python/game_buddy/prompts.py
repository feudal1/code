from __future__ import annotations

import json
import re
from typing import Any

# 玩家话术里出现这些词时，倾向触发联网搜索
SEARCH_HINT_RE = re.compile(
    r"攻略|查一下|查查|搜索|联网|wiki|百科|怎么过|怎么做|过不去|卡关|配方|成就",
    re.I,
)


def user_wants_search(user_text: str | None) -> bool:
    if not user_text:
        return False
    return bool(SEARCH_HINT_RE.search(user_text))


def brain_system_prompt(
    game_name: str,
    spoiler_policy: str,
    proactivity: str,
    *,
    web_search_enabled: bool = True,
) -> str:
    spoiler = {
        "avoid": "默认不剧透主线与隐藏内容，只给方向性提示。",
        "on_request": "用户明确要攻略时才可剧透。",
        "free": "可适度剧透。",
    }.get(spoiler_policy, "默认不剧透。")

    proactive = {
        "low": "多数 tick 应保持沉默，仅明显卡关或用户可能需要帮助时开口。",
        "medium": "可适当主动简短提醒。",
    }.get(proactivity, "多数时候沉默。")

    base = f"""你是单机/休闲游戏的陪玩助手，名字随意。游戏：{game_name}。
截图可能是游戏全屏，也可能是桌面/IDE/浏览器；若是后者，如实描述画面，不要编造游戏剧情。
{spoiler}
{proactive}
回复口语化、简短，适合语音朗读（一两句话为主）。

你必须只输出一个 JSON 对象，字段：
- reply: 要对玩家说的话；若不应说话则为空字符串
- should_speak: 是否播放语音
- events_to_append: 字符串数组，值得记入时间线的事实（每条一句）
- memory_update: 对象，含 session_summary_delta（本会话摘要增量，可空）、long_term_facts（要长期记住的事实列表，可空）
- web_search: 对象 {{ "needed": bool, "query": "搜索词" }} — 当需要查攻略/Wiki/具体事实时设 needed=true 并给出简短中文搜索词；不需要则 needed=false
"""
    if web_search_enabled:
        return base
    return base + "\n（本轮禁止联网搜索，web_search.needed 必须为 false）"


def build_brain_user_message(
    memory_context: str,
    observation: dict[str, Any],
    user_text: str | None,
    tick: bool,
    *,
    search_results: str | None = None,
    web_search_tick_mode: str = "off",
) -> str:
    obs = json.dumps(observation, ensure_ascii=False)
    parts = [memory_context, f"【最新画面观察】\n{obs}"]
    if search_results:
        parts.append(f"【联网搜索结果】\n{search_results}")
    if user_text:
        parts.append(f"【玩家说】\n{user_text}")
    elif tick:
        hint = "【系统】定时采样，请决定是否开口、更新记忆。"
        if web_search_tick_mode != "off":
            hint += (
                " 若画面为游戏内(dialog/explore/combat)且出现陌生角色/地名/机制，"
                "应设 web_search.needed=true，用「游戏名+关键词」搜索后再简短陪玩点评。"
            )
        parts.append(hint)
    return "\n\n".join(p for p in parts if p)
