"""桌面字幕条：网易歌词样式，显示 KiraAI 的回复文本。

用法：
  pythonw desktop_subtitle.py "初始文本"   # 常驻启动；已有实例在跑则转发文本后退出
  给已运行的实例更新文本：向 127.0.0.1:$KIRA_SUBTITLE_PORT(默认8795) 发一段 UTF-8 后断开
  结构化消息（JSON）：{"cmd":"show","id":"x","text":"..."} 显示并记 id；
    {"cmd":"hide","id":"x"} 只在当前显示的就是 id 这条时才隐藏（监督代理读完自动隐藏用，
    不带 id 的 hide = 无条件隐藏）。纯文本协议保持不变。

操作：按住文字拖动位置；双击或右键关闭（下条回复会自动重新拉起）。
仅用标准库 + tkinter，配 KiraAI 自带 venv 的 pythonw.exe 运行（无控制台窗口）。
"""
import json
import os
import queue
import socket
import sys
import threading
from pathlib import Path

PORT = int(os.environ.get("KIRA_SUBTITLE_PORT", "8795"))
POS_FILE = Path(__file__).with_suffix(".pos.json")
HIDE_CMD = "__KIRA_SUBTITLE_HIDE__"  # 推这段文本 = 隐藏窗口，等下条回复再显示
BG = "black"        # 透明色键
FILL = "#FFD54A"    # 歌词金黄
OUTLINE = "#101010"
MAX_WIDTH = 900     # 单行最大像素宽
MAX_LINES = 6       # 最多行数（按顿号分行后行数会多），超出截断加省略号


def notify_running(text: str) -> bool:
    """已有实例在跑时把文本转发给它。"""
    try:
        with socket.create_connection(("127.0.0.1", PORT), timeout=1) as s:
            s.sendall(text.encode("utf-8"))
        return True
    except OSError:
        return False


def main():
    import tkinter as tk
    from tkinter import font as tkfont

    initial = " ".join(sys.argv[1:]).strip()

    srv = socket.socket()
    try:
        # Windows 下不设 SO_REUSEADDR，端口被占即失败 → 单实例判定
        srv.bind(("127.0.0.1", PORT))
        srv.listen(4)
    except OSError:
        srv.close()
        if initial:
            notify_running(initial)
        return

    root = tk.Tk()
    root.overrideredirect(True)
    root.attributes("-topmost", True)
    root.attributes("-transparentcolor", BG)
    base = tkfont.Font(family="Microsoft YaHei", size=22, weight="bold")
    canvas = tk.Canvas(root, bg=BG, highlightthickness=0)
    canvas.pack()

    def wrap_width(text: str) -> list[str]:
        """超宽时按像素折行（顿号分行后单句仍超宽才用得上）。"""
        lines, cur = [], ""
        for ch in text:
            if cur and base.measure(cur + ch) > MAX_WIDTH:
                lines.append(cur)
                cur = ch
            else:
                cur += ch
        if cur:
            lines.append(cur)
        return lines

    def split_clauses(text: str) -> list[str]:
        """按顿号拆分句，顿号留在句尾；没有顿号就是原文本一段。"""
        clauses, cur = [], ""
        for ch in text:
            cur += ch
            if ch == "、":
                clauses.append(cur)
                cur = ""
        if cur:
            clauses.append(cur)
        return clauses

    def layout(text: str) -> list[str]:
        text = " ".join(text.split())
        # 先按顿号逐句成行（歌词式断句），单句超宽再按像素折行
        lines: list[str] = []
        for clause in split_clauses(text):
            lines.extend(wrap_width(clause))
        if len(lines) > MAX_LINES:
            lines = lines[:MAX_LINES]
            last = lines[-1]
            while last and base.measure(last + "…") > MAX_WIDTH:
                last = last[:-1]
            lines[-1] = last + "…"
        return lines

    def redraw(text: str):
        canvas.delete("all")
        lines = layout(text)
        pad = 12
        lh = base.metrics("linespace") + 8
        w = max((base.measure(l) for l in lines), default=0) + pad * 2 + 4
        h = lh * len(lines) + pad * 2
        canvas.config(width=w, height=h)
        y = pad
        for l in lines:
            for dx in (-2, -1, 0, 1, 2):
                for dy in (-2, -1, 0, 1, 2):
                    if dx or dy:
                        canvas.create_text(pad + dx, y + dy, text=l, font=base, fill=OUTLINE, anchor="nw")
            canvas.create_text(pad, y, text=l, font=base, fill=FILL, anchor="nw")
            y += lh
        root.update_idletasks()
        # 首次显示或窗口越界时摆放：默认屏幕底部居中，否则记住的位置
        x, y0 = root.winfo_x(), root.winfo_y()
        if (x, y0) == (0, 0) or not placed["ok"]:
            try:
                pos = json.loads(POS_FILE.read_text(encoding="utf-8"))
                x, y0 = int(pos["x"]), int(pos["y"])
            except (OSError, ValueError, KeyError):
                sw, sh = root.winfo_screenwidth(), root.winfo_screenheight()
                x = max(0, (sw - root.winfo_width()) // 2)
                y0 = max(0, sh - root.winfo_height() - 120)
            root.geometry(f"+{x}+{y0}")
            placed["ok"] = True

    placed = {"ok": False}

    def save_pos():
        try:
            POS_FILE.write_text(
                json.dumps({"x": root.winfo_x(), "y": root.winfo_y()}), encoding="utf-8"
            )
        except OSError:
            pass

    drag = {"x": 0, "y": 0}

    def on_press(e):
        drag["x"], drag["y"] = e.x, e.y

    def on_move(e):
        root.geometry(f"+{e.x_root - drag['x']}+{e.y_root - drag['y']}")

    canvas.bind("<ButtonPress-1>", on_press)
    canvas.bind("<B1-Motion>", on_move)
    canvas.bind("<ButtonRelease-1>", lambda e: save_pos())
    canvas.bind("<Double-Button-1>", lambda e: root.destroy())
    canvas.bind("<Button-3>", lambda e: root.destroy())

    def serve():
        while True:
            try:
                conn, _ = srv.accept()
            except OSError:
                return
            conn.settimeout(2)
            data = b""
            try:
                while len(data) < 65536:
                    chunk = conn.recv(4096)
                    if not chunk:
                        break
                    data += chunk
            except OSError:
                pass
            finally:
                conn.close()
            if data:
                inbox.put(data.decode("utf-8", "replace"))

    inbox = queue.Queue()

    current_id = {"v": ""}

    def handle_message(raw: str):
        """结构化消息 {"cmd":"show"/"hide","id":...,"text":...}（监督代理用，读完自动隐藏
        且只隐藏自己那条）；不带 cmd 的纯文本照旧直接显示（Kira/Electron 旧协议不变）。"""
        msg = None
        stripped = raw.strip()
        if stripped.startswith("{") and stripped.endswith("}"):
            try:
                parsed = json.loads(stripped)
                if isinstance(parsed, dict) and parsed.get("cmd"):
                    msg = parsed
            except ValueError:
                msg = None
        if msg is None:
            current_id["v"] = ""
            redraw(raw)
            root.deiconify()
            return
        cmd = str(msg.get("cmd"))
        if cmd == "show":
            current_id["v"] = str(msg.get("id") or "")
            redraw(str(msg.get("text") or ""))
            root.deiconify()
        elif cmd == "hide":
            want = str(msg.get("id") or "")
            if not want or want == current_id["v"]:
                current_id["v"] = ""
                try:
                    root.withdraw()
                except Exception:
                    pass

    def poll():
        # 一次把队列排空并按顺序逐条处理：只留最后一条会让「show+hide」连推时丢 show
        msgs = []
        try:
            while True:
                msgs.append(inbox.get_nowait())
        except queue.Empty:
            pass
        for text in msgs:
            if text.strip() == HIDE_CMD:
                root.withdraw()
            else:
                handle_message(text)
        root.after(120, poll)

    threading.Thread(target=serve, daemon=True).start()
    redraw(initial or "Kira 字幕待机中…")
    poll()
    root.mainloop()


if __name__ == "__main__":
    main()
