
import sys

from ptools import register_command

from .file_memory import get_sys_prompt_content, save_messages_to_file


@register_command('llm', 'reset')
def reset_history_cmd(confirm: bool = False):
    """清空对话历史（--confirm 跳过交互确认）

    confirm: --confirm 确认重置，无需交互确认
    """
    if confirm or _confirm_prompt():
        messages = [{"role": "system", "content": get_sys_prompt_content()}]
        save_messages_to_file(messages)
        print("对话历史已重置")
    else:
        print("操作已取消")


def _confirm_prompt() -> bool:
    try:
        answer = input("确定要重置记忆吗？(y/n): ").strip().lower()
    except (EOFError, KeyboardInterrupt):
        return False
    return answer in ("y", "yes")


if __name__ == "__main__":
    if "--confirm" in sys.argv or "-c" in sys.argv:
        reset_history_cmd(confirm=True)
    else:
        reset_history_cmd()
