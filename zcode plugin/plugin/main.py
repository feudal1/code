import asyncio
import time

from core.plugin import BasePlugin, logger, register


class ZcodeBridgePlugin(BasePlugin):
    """ZCode 桥接插件：给 KiraAI 的大脑注册一个 zcode_task 工具。

    机器人在聊天中可以把"操作这台电脑"的任务委托给 ZCode 编程助手
    （无头模式子进程），拿到结果后用自己的口吻回复。QQ、webchat 等
    所有入口同样生效，因为工具长在大脑上。
    """

    async def initialize(self):
        cfg = self.plugin_cfg
        self.node_path = str(cfg.get("node_path", "node"))
        self.cli_path = str(cfg.get("cli_path", r"D:\zcode\resources\glm\zcode.cjs"))
        self.work_dir = str(cfg.get("work_dir", "E:/code"))
        self.max_turns = int(cfg.get("max_turns", 25))
        self.timeout = float(cfg.get("timeout", 240))
        self.mode = str(cfg.get("mode", "build"))
        self.allowed_tools = str(cfg.get("allowed_tools", "")).strip()
        logger.info(
            f"[ZCodeBridge] ready, work_dir={self.work_dir}, mode={self.mode}, "
            f"max_turns={self.max_turns}, timeout={self.timeout:.0f}s"
        )

    async def terminate(self):
        pass

    @register.tool(
        name="zcode_task",
        description=(
            "把电脑上的任务委托给 ZCode 编程助手执行：它能读写文件、运行命令、"
            "搜索网页、编写和调试代码。适合：改代码/写脚本、批量整理文件、"
            "在本机查资料并汇总等需要实际操作这台电脑的任务。纯聊天或闲聊不要用。"
            "task 用一句清晰的话描述要达成的目标。"
        ),
        params={
            "type": "object",
            "properties": {
                "task": {
                    "type": "string",
                    "description": "要完成的任务，描述目标而不是步骤",
                },
            },
            "required": ["task"],
        },
    )
    async def zcode_task(self, task: str) -> dict:
        task = (task or "").strip()
        if not task:
            return {"ok": False, "error": "task is empty"}

        argv = [
            self.node_path, self.cli_path,
            "-p", task,
            "--cwd", self.work_dir,
            "--max-turns", str(self.max_turns),
            "--mode", self.mode,
            "--no-color",
        ]
        if self.allowed_tools:
            argv += ["--allowed-tools", self.allowed_tools]

        started = time.monotonic()
        try:
            proc = await asyncio.create_subprocess_exec(
                *argv,
                stdout=asyncio.subprocess.PIPE,
                stderr=asyncio.subprocess.PIPE,
                cwd=self.work_dir,
            )
        except Exception as e:
            return {"ok": False, "error": f"failed to launch zcode: {e}"}

        try:
            out, err = await asyncio.wait_for(proc.communicate(), timeout=self.timeout)
        except asyncio.TimeoutError:
            proc.kill()
            return {"ok": False, "error": f"zcode timed out after {self.timeout:.0f}s"}

        duration = round(time.monotonic() - started)
        output = (out or b"").decode("utf-8", "replace").strip()
        errors = (err or b"").decode("utf-8", "replace").strip()

        if proc.returncode != 0:
            tail = errors[-2000:] or output[-2000:]
            return {"ok": False, "returncode": proc.returncode, "error": tail}

        logger.info(f"[ZCodeBridge] task done in {duration}s")
        return {"ok": True, "duration_s": duration, "output": output[-8000:] or "(no output)"}
