import asyncio
import os
import subprocess

from core.plugin import BasePlugin, PageMenu, PluginPage, logger, register


class RestartPlugin(BasePlugin):
    """重启按钮：WebUI 侧边栏一个页面，点一下让 KiraAI 自杀再复活。

    原理：接口先返回响应，再延迟派生一个隐形 helper——
    taskkill 本进程树 → start 原启动 bat（默认 C:\\Users\\chen\\bin\\kira.bat）。
    """

    async def initialize(self):
        self.launch_bat = str(self.plugin_cfg.get("launch_bat", r"C:\Users\chen\bin\kira.bat"))
        self.work_dir = str(self.plugin_cfg.get("work_dir", r"E:\code\KiraAI"))
        self.delay = float(self.plugin_cfg.get("delay", 1))
        logger.info("[Restart] ready")

    async def terminate(self):
        pass

    @register.page(
        "/restart",
        menu=PageMenu(label={"zh": "重启 Kira", "en": "Restart Kira"}, icon="RefreshCw", order=99),
    )
    def restart_page(self) -> PluginPage:
        return PluginPage.from_folder("./web")

    @register.api("POST", "/restart", auth=False)
    async def api_restart(self):
        asyncio.get_running_loop().call_later(0.8, self._do_restart)
        logger.warning("[Restart] restart requested")
        return {"restarting": True}

    @register.api("GET", "/ping", auth=False)
    async def api_ping(self):
        return {"ok": True}

    def _do_restart(self):
        pid = os.getpid()
        delay = int(max(self.delay, 1))
        helper = (
            f"ping -n {delay + 1} 127.0.0.1 >nul & "
            f"taskkill /F /PID {pid} /T & "
            f'cd /d "{self.work_dir}" & '
            f'start "KiraAI" "{self.launch_bat}"'
        )
        try:
            subprocess.Popen(
                ["cmd", "/c", helper],
                creationflags=subprocess.CREATE_NO_WINDOW,
                close_fds=True,
            )
            logger.warning(f"[Restart] killing pid {pid} in {delay}s, relaunch via {self.launch_bat}")
        except Exception as e:
            logger.error(f"[Restart] failed to spawn helper: {e}")
