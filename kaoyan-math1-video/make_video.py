# -*- coding: utf-8 -*-
"""
考研数学一 · 矩阵基础题精讲视频生成器
题目：设 A=[[2,1],[1,1]], B=[[1,2],[3,4]]，解矩阵方程 AX=B
三阶段：tts(旁白) -> render(幻灯片) -> mux(合成MP4)
"""
import sys, os, subprocess, asyncio, wave

sys.stdout.reconfigure(encoding="utf-8")
BASE = os.path.dirname(os.path.abspath(__file__))
FRAMES = os.path.join(BASE, "frames")
AUDIO = os.path.join(BASE, "audio")
OUT = os.path.join(BASE, "out")
FFMPEG = None  # lazy

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.patches import Rectangle, Circle, FancyBboxPatch
from matplotlib.font_manager import FontProperties
import numpy as np
import imageio_ffmpeg

plt.rcParams["mathtext.fontset"] = "cm"

FONT = "C:/Windows/Fonts/msyh.ttc"
FONT_B = "C:/Windows/Fonts/msyhbd.ttc"

BG = "#f8f6f1"; INK = "#23252f"; BLUE = "#2f6fed"; ORANGE = "#e8590c"
GREEN = "#2b8a3e"; LINE = "#e3ddcf"; MUT = "#8a8578"

VOICE = "zh-CN-YunxiNeural"
RATE = "+8%"
LEAD = 0.6   # 场景开始到旁白开始的留白
TAIL = 1.2   # 旁白结束到下一场景的留白


# ---------------- 绘图基础 ----------------

def ctext(ax, x, y, s, size=18, color=INK, bold=False, ha="center", va="center", alpha=1.0):
    fp = FontProperties(fname=FONT_B if bold else FONT)
    ax.text(x, y, s, fontproperties=fp, fontsize=size, color=color,
            ha=ha, va=va, alpha=alpha, linespacing=1.45)


def mtext(ax, x, y, s, size=18, color=INK, ha="center", va="center", bold=False):
    ax.text(x, y, s, fontsize=size, color=color, ha=ha, va=va)


def card(ax, x0, y0, x1, y1, fc="#ffffff", ec=LINE, lw=1.6, rs=1.2):
    ax.add_patch(FancyBboxPatch((x0, y0), x1 - x0, y1 - y0,
                 boxstyle=f"round,pad=0,rounding_size={rs}", fc=fc, ec=ec, lw=lw))


def pill(ax, cx, cy, text, w, h=6.5, fc="#eef3ff", ec=BLUE, tc=BLUE, fs=15):
    ax.add_patch(FancyBboxPatch((cx - w / 2, cy - h / 2), w, h,
                 boxstyle="round,pad=0,rounding_size=3.2", fc=fc, ec=ec, lw=1.6))
    ctext(ax, cx, cy, text, size=fs, color=tc, bold=True)


def draw_matrix(ax, cx, cy, M, cw=7.0, ch=9.0, fs=19, delim="bracket", color=INK, lw=2.0):
    """在(cx,cy)中心画矩阵/行列式，元素自动包 mathtext。返回(宽,高)。"""
    rows, cols = len(M), len(M[0])
    w, h = cols * cw, rows * ch
    for i, row in enumerate(M):
        for j, el in enumerate(row):
            ex = cx + (j - (cols - 1) / 2) * cw
            ey = cy + ((rows - 1) / 2 - i) * ch
            s = el if (isinstance(el, str) and el.startswith("$")) else f"${el}$"
            ax.text(ex, ey, s, fontsize=fs, color=color, ha="center", va="center")
    x0, x1 = cx - w / 2 - 2.6, cx + w / 2 + 2.6
    top, bot = cy + h / 2 + 2.0, cy - h / 2 - 2.0
    if delim == "bracket":
        arm = 2.4
        for x, d in ((x0, 1), (x1, -1)):
            ax.plot([x, x], [bot, top], color=color, lw=lw, solid_capstyle="round")
            ax.plot([x, x + d * arm], [top, top], color=color, lw=lw, solid_capstyle="round")
            ax.plot([x, x + d * arm], [bot, bot], color=color, lw=lw, solid_capstyle="round")
    elif delim == "det":
        for x in (x0, x1):
            ax.plot([x, x], [bot, top], color=color, lw=lw, solid_capstyle="round")
    return w + 9, h + 4


def new_canvas(scene_title=None, idx=0, n=8, header=True):
    fig = plt.figure(figsize=(19.2, 10.8), dpi=100)
    ax = fig.add_axes([0, 0, 1, 1])
    ax.set_xlim(0, 192); ax.set_ylim(0, 108); ax.axis("off")
    ax.add_patch(Rectangle((0, 0), 192, 108, fc=BG, ec="none"))
    if header:
        ax.add_patch(Rectangle((0, 97.5), 192, 10.5, fc=INK, ec="none"))
        if scene_title:
            ctext(ax, 9, 102.9, scene_title, size=16, bold=True, color="#ffffff", ha="left")
        ctext(ax, 183, 102.9, "考研数学一 · 线性代数", size=12, color="#ffffff",
              ha="right", alpha=0.72)
        for k in range(n):
            c = BLUE if k == idx else "#d9d3c5"
            ax.add_patch(Circle((96 - (n - 1) / 2 * 3.4 + k * 3.4, 3.4), 0.85, fc=c, ec="none"))
    return fig, ax


def section(ax, text):
    ax.add_patch(Rectangle((10, 87.2), 1.6, 5.2, fc=BLUE, ec="none"))
    ctext(ax, 14.5, 89.8, text, size=20, bold=True, ha="left")


def check_mark(ax, x, y, size=30, color=GREEN):
    ax.text(x, y, "✓", fontsize=size, color=color, ha="center", va="center",
            fontfamily="DejaVu Sans", fontweight="bold")


# ---------------- 各场景 ----------------

def s1_cover():
    fig, ax = new_canvas(header=False)
    ax.add_patch(Rectangle((0, 78), 192, 30, fc=INK, ec="none"))
    ctext(ax, 96, 98, "考研数学一 · 线性代数", size=20, color="#9db9f5", bold=True)
    ctext(ax, 96, 88.5, "矩阵基础题精讲", size=40, bold=True, color="#ffffff")
    ctext(ax, 96, 65, "解矩阵方程", size=26)
    mtext(ax, 96, 55.5, "$AX = B$", size=34, color=BLUE)
    pill(ax, 60, 40, "行列式", 24, fs=16)
    pill(ax, 96, 40, "逆矩阵", 24, fs=16)
    pill(ax, 132, 40, "矩阵乘法", 28, fs=16)
    ctext(ax, 96, 24, "一题串联三大高频考点 · 约 3 分钟 · 零基础友好", size=15, color=MUT)
    ax.add_patch(Rectangle((66, 17), 60, 0.7, fc="#d9d3c5", ec="none"))
    fig.savefig(os.path.join(FRAMES, "s1.png")); plt.close(fig)


def s2_problem():
    fig, ax = new_canvas("题目", 1)
    section(ax, "题目")
    card(ax, 14, 36, 178, 84)
    ctext(ax, 24, 75, "设矩阵", size=20, ha="left")
    draw_matrix(ax, 52, 73, [["2", "1"], ["1", "1"]], fs=21)
    ctext(ax, 70, 73, "，", size=20)
    ctext(ax, 82, 75, "矩阵", size=20, ha="left")
    draw_matrix(ax, 112, 73, [["1", "2"], ["3", "4"]], fs=21)
    ctext(ax, 130, 73, "，", size=20)
    ctext(ax, 24, 56, "求矩阵 X，使得", size=20, ha="left")
    mtext(ax, 58, 56, "$AX = B$", size=24)
    mtext(ax, 24, 45, "", size=10, ha="left")
    card(ax, 14, 14, 178, 26, fc="#fff4e6", ec=ORANGE, lw=1.6)
    ctext(ax, 96, 20, "【建议暂停视频，自己先做一遍，再回来对答案】",
          size=17, bold=True, color=ORANGE)
    fig.savefig(os.path.join(FRAMES, "s2.png")); plt.close(fig)


def s3_points():
    fig, ax = new_canvas("考点分析", 2)
    section(ax, "考点分析：一题三考点")
    xs = [38, 96, 154]
    titles = ["① 行列式", "② 逆矩阵", "③ 矩阵乘法"]
    subs = ["判断 A 是否可逆", "伴随矩阵法 · 二阶口诀", "左行 × 右列"]
    for x, t, s in zip(xs, titles, subs):
        card(ax, x - 26, 52, x + 26, 80)
        ax.add_patch(Rectangle((x - 26, 77), 52, 3, fc=BLUE, ec="none"))
        ctext(ax, x, 68.5, t, size=20, bold=True, color=BLUE)
        ctext(ax, x, 58.5, s, size=15, color=INK)
    card(ax, 14, 14, 178, 40, fc="#fff4e6", ec=ORANGE, lw=1.8)
    ax.add_patch(Circle((40, 33.5), 2.6, fc=ORANGE, ec="none"))
    ax.text(40, 33.4, "!", fontsize=15, color="#ffffff", ha="center", va="center", fontweight="bold")
    ctext(ax, 100, 33.5, "易错点：矩阵乘法不满足交换律", size=19, bold=True, color=ORANGE)
    mtext(ax, 96, 23.5, r"$AX=B \;\Rightarrow\; X=A^{-1}B$", size=21, color=INK)
    ctext(ax, 96, 17.5, "（等式两边同乘，且是左乘，不是右乘）", size=13, color=MUT)
    fig.savefig(os.path.join(FRAMES, "s3.png")); plt.close(fig)


def s4_det():
    fig, ax = new_canvas("Step 1 · 行列式判断可逆", 3)
    section(ax, "Step 1 · 先算行列式 |A|")
    mtext(ax, 34, 70, "$|A| \\;=\\;$", size=24)
    draw_matrix(ax, 55, 70, [["2", "1"], ["1", "1"]], delim="det", fs=21)
    mtext(ax, 105, 70, r"$=\;2\times 1-1\times 1\;=\;1$", size=24)
    mtext(ax, 34, 52, r"$|A| = 1 \neq 0$", size=24, color=GREEN)
    card(ax, 14, 14, 178, 34, fc="#eaf6ec", ec=GREEN, lw=1.8)
    mtext(ax, 44, 26, r"$|A|\neq 0$", size=21, color=GREEN)
    ctext(ax, 60, 26, "→ A 可逆，方程 AX = B 有唯一解", size=19, color=GREEN, bold=True, ha="left")
    fig.savefig(os.path.join(FRAMES, "s4.png")); plt.close(fig)


def s5_inv():
    fig, ax = new_canvas("Step 2 · 求逆矩阵", 4)
    section(ax, "Step 2 · 二阶求逆十二字诀")
    card(ax, 26, 72.5, 166, 84.5, fc="#fff4e6", ec=ORANGE, lw=1.8)
    ctext(ax, 96, 78.5, "主对角互换 · 副对角变号 · 除以行列式",
          size=20, bold=True, color=ORANGE)
    mtext(ax, 34, 58, "$A^{-1} = \\dfrac{1}{|A|}\\;\\times$", size=24)
    draw_matrix(ax, 64, 58, [["$d$", "$-b$"], ["$-c$", "$a$"]], fs=21)
    ctext(ax, 132, 58, "其中 A = ", size=15, color=MUT)
    draw_matrix(ax, 152, 58, [["$a$", "$b$"], ["$c$", "$d$"]], fs=18, cw=5.5, ch=7, color=MUT)
    ctext(ax, 150, 42, "代入：主对角 (2,1)→(1,2)，副对角 (1,1)→(-1,-1)，|A| = 1",
          size=14, color=MUT)
    mtext(ax, 40, 26, "$A^{-1} =$", size=22)
    draw_matrix(ax, 66, 26, [["1", "$-1$"], ["$-1$", "2"]], fs=21, color=BLUE)
    ctext(ax, 120, 26, "← A 的逆矩阵", size=15, color=MUT)
    fig.savefig(os.path.join(FRAMES, "s5.png")); plt.close(fig)


def s6_mul():
    fig, ax = new_canvas("Step 3 · 矩阵乘法求 X", 5)
    section(ax, "Step 3 · 左行乘右列，求出 X")
    mtext(ax, 22, 72, "$X =$", size=22)
    draw_matrix(ax, 44, 72, [["1", "$-1$"], ["$-1$", "2"]], fs=19, cw=6, ch=7.5)
    mtext(ax, 64, 72, "$\\times$", size=22)
    draw_matrix(ax, 84, 72, [["1", "2"], ["3", "4"]], fs=19, cw=6, ch=7.5)
    mtext(ax, 104, 72, "$=$", size=22)
    ctext(ax, 140, 72, "← 左行 × 右列", size=16, color=MUT)
    mtext(ax, 52, 52, r"$x_{11}=1\times 1+(-1)\times 3=-2$", size=19, ha="left")
    mtext(ax, 110, 52, r"$x_{12}=1\times 2+(-1)\times 4=-2$", size=19, ha="left")
    mtext(ax, 52, 42, r"$x_{21}=(-1)\times 1+2\times 3=5$", size=19, ha="left")
    mtext(ax, 110, 42, r"$x_{22}=(-1)\times 2+2\times 4=6$", size=19, ha="left")
    card(ax, 30, 8.5, 162, 33.5, fc="#eef3ff", ec=BLUE, lw=1.8)
    mtext(ax, 62, 21, "$X =$", size=22, color=BLUE)
    draw_matrix(ax, 84, 21, [["$-2$", "$-2$"], ["5", "6"]], fs=21, color=BLUE)
    fig.savefig(os.path.join(FRAMES, "s6.png")); plt.close(fig)


def s7_check():
    fig, ax = new_canvas("验算", 6)
    section(ax, "验算：AX 是否等于 B？")
    draw_matrix(ax, 30, 70, [["2", "1"], ["1", "1"]], fs=19, cw=6, ch=7.5)
    mtext(ax, 48, 70, "$\\times$", size=22)
    draw_matrix(ax, 68, 70, [["$-2$", "$-2$"], ["5", "6"]], fs=19, cw=6, ch=7.5)
    mtext(ax, 88, 70, "$=$", size=22)
    draw_matrix(ax, 118, 70, [["$-4+5$", "$-4+6$"], ["$-2+5$", "$-2+6$"]],
                fs=17, cw=13, ch=7.5)
    mtext(ax, 146, 70, "$=$", size=22)
    draw_matrix(ax, 164, 70, [["1", "2"], ["3", "4"]], fs=19, cw=6, ch=7.5, color=GREEN)
    mtext(ax, 96, 46, r"$AX = B$", size=22, color=GREEN)
    card(ax, 30, 14, 162, 34, fc="#eaf6ec", ec=GREEN, lw=1.8)
    check_mark(ax, 46, 24, size=30)
    ctext(ax, 108, 24, "验算通过，答案正确", size=20, bold=True, color=GREEN)
    fig.savefig(os.path.join(FRAMES, "s7.png")); plt.close(fig)


def s8_summary():
    fig, ax = new_canvas("总结", 7)
    section(ax, "总结：解 AX=B 的套路")
    steps = [
        ("1", "算行列式：|A|≠0 → A 可逆"),
        ("2", "口诀求出 A 的逆"),
        ("3", "X = A逆B，左行乘右列"),
        ("4", "验算 AX = B"),
    ]
    y0 = 78
    for i, (num, txt) in enumerate(steps):
        y = y0 - i * 13
        ax.add_patch(Circle((24, y), 3.4, fc=BLUE, ec="none"))
        ax.text(24, y, num, fontsize=15, color="#ffffff", ha="center", va="center")
        ctext(ax, 32, y, txt, size=17, ha="left")
        if i < 3:
            ax.plot([24, 24], [y - 4.4, y - 8.6], color="#c9c2b2", lw=1.6)
    card(ax, 88, 56, 182, 88, fc="#fff4e6", ec=ORANGE, lw=1.8)
    ctext(ax, 135, 82, "二阶求逆十二字诀", size=17, bold=True, color=ORANGE)
    ctext(ax, 135, 71.5, "主对角互换", size=17, bold=True)
    ctext(ax, 135, 64.5, "副对角变号", size=17, bold=True)
    ctext(ax, 135, 57.5, "除以行列式", size=17, bold=True)
    card(ax, 88, 26, 182, 48, fc="#eef3ff", ec=BLUE, lw=1.8)
    ctext(ax, 135, 42.5, "高阶另解：初等行变换", size=16, bold=True, color=BLUE)
    mtext(ax, 135, 33.5, r"$(A\,|\,B)\to(E\,|\,X)$", size=19, color=BLUE)
    ctext(ax, 96, 10, "熟能生巧，考场稳拿 · 下期见", size=15, color=MUT)
    fig.savefig(os.path.join(FRAMES, "s8.png")); plt.close(fig)


# ---------------- 场景表 ----------------

SCENES = [
    dict(fid="s1", min_dur=4.0, n1="大家好！今天我们练一道考研数学一的基础矩阵题——解矩阵方程。这道题很简单，但它把行列式、逆矩阵、矩阵乘法三个高频考点串成了一条线，特别适合刚开始复习线性代数的同学。我们开始。"),
    dict(fid="s2", min_dur=10.0, n1="看题目：设矩阵 A，第一行 2、1，第二行 1、1；矩阵 B，第一行 1、2，第二行 3、4。求矩阵 X，使得 A 乘 X 等于 B。建议现在暂停视频，自己先动手做一遍，再回来对答案。"),
    dict(fid="s3", min_dur=8.0, n1="这道题考三件事：第一，用行列式判断 A 可不可逆；第二，会求逆矩阵；第三，矩阵乘法要算得准。特别提醒：矩阵乘法没有交换律，从 AX 等于 B 解出 X，要在等式两边同时左乘 A 的逆，也就是 X 等于 A 逆乘 B，千万不能写成 B 乘 A 逆。"),
    dict(fid="s4", min_dur=8.0, n1="第一步，算行列式。二阶行列式：主对角线相乘，减去副对角线相乘。A 的行列式等于 2 乘 1，减 1 乘 1，等于 1，不等于 0，所以 A 可逆，方程有唯一解。"),
    dict(fid="s5", min_dur=10.0, n1="第二步，求逆矩阵。二阶矩阵有一个十二字口诀：主对角互换，副对角变号，再除以行列式。A 的逆，就等于 1 比 1 乘以这个新矩阵：主对角保持 1 和 2，副对角变号成负 1 和负 1。所以 A 的逆等于：1、负 1、负 1、2。"),
    dict(fid="s6", min_dur=12.0, n1="第三步，X 等于 A 逆乘 B。矩阵乘法，左行乘右列。左上角：1 乘 1，加负 1 乘 3，等于负 2。右上角：1 乘 2，加负 1 乘 4，等于负 2。左下角：负 1 乘 1，加 2 乘 3，等于 5。右下角：负 1 乘 2，加 2 乘 4，等于 6。所以 X 等于：负 2、负 2、5、6。"),
    dict(fid="s7", min_dur=8.0, n1="别急着收工，验算一下。A 乘 X：第一行乘第一列，负 4 加 5 等于 1；第一行乘第二列，负 4 加 6 等于 2；第二行乘第一列，负 2 加 5 等于 3；第二行乘第二列，负 2 加 6 等于 4。正好等于 B，验算通过。"),
    dict(fid="s8", min_dur=10.0, n1="总结一下。解 AX 等于 B，四步走：一算行列式确认可逆，二用口诀求 A 逆，三左行乘右列算出 X，最后验算。二阶求逆十二字诀：主对角互换、副对角变号、除以行列式。如果是三阶或更高阶，就用初等行变换，把 A 和 B 拼在一起，左边化成单位矩阵，右边就是 X。这道题就到这里，我们下期见！"),
]

DRAWERS = [s1_cover, s2_problem, s3_points, s4_det, s5_inv, s6_mul, s7_check, s8_summary]


# ---------------- 阶段：TTS ----------------

def stage_tts():
    import edge_tts
    for i, sc in enumerate(SCENES):
        mp3 = os.path.join(AUDIO, f"{sc['fid']}.mp3")
        wav = os.path.join(AUDIO, f"{sc['fid']}.wav")
        if not os.path.exists(mp3):
            asyncio.run(edge_tts.Communicate(sc["n1"], VOICE, rate=RATE).save(mp3))
            print(f"[tts] {sc['fid']} mp3 done")
        subprocess.run([FFMPEG, "-y", "-i", mp3, "-ar", "22050", "-ac", "1",
                        "-sample_fmt", "s16", wav], check=True,
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        with wave.open(wav, "rb") as w:
            dur = w.getnframes() / w.getframerate()
        print(f"[tts] {sc['fid']}: {dur:.2f}s")


# ---------------- 阶段：渲染 ----------------

def stage_render():
    for fn in DRAWERS:
        fn()
        print(f"[render] {fn.__name__} done")


# ---------------- 阶段：合成 ----------------

def wav_frames(path):
    with wave.open(path, "rb") as w:
        return np.frombuffer(w.readframes(w.getnframes()), dtype=np.int16), w.getframerate()


def stage_mux():
    durs, sr, chunks = [], 22050, []
    t = 0.0
    starts = []
    for sc in SCENES:
        data, sr = wav_frames(os.path.join(AUDIO, f"{sc['fid']}.wav"))
        adur = len(data) / sr
        dur = max(sc["min_dur"], LEAD + adur + TAIL)
        durs.append(dur); starts.append(t)
        lead = np.zeros(int(round(LEAD * sr)), dtype=np.int16)
        tail_n = int(round(dur - LEAD * sr - len(data) / sr))
        tail = np.zeros(max(0, tail_n), dtype=np.int16)
        chunks += [lead, data, tail]
        t += dur
    total = t
    timeline = np.concatenate(chunks)
    timeline = np.pad(timeline, (0, max(0, int(round(total * sr)) - len(timeline))))
    awav = os.path.join(AUDIO, "timeline.wav")
    with wave.open(awav, "wb") as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(sr)
        w.writeframes(timeline.tobytes())
    print(f"[mux] total {total:.2f}s, starts: {[round(s,1) for s in starts]}")

    lst = os.path.join(BASE, "concat.txt")
    with open(lst, "w", encoding="utf-8") as f:
        f.write("ffconcat version 1.0\n")
        for sc, d in zip(SCENES, durs):
            f.write(f"file '{FRAMES.replace(os.sep, '/')}/{sc['fid']}.png'\nduration {d:.3f}\n")
        f.write(f"file '{FRAMES.replace(os.sep, '/')}/{SCENES[-1]['fid']}.png'\n")

    silent = os.path.join(OUT, "video_silent.mp4")
    subprocess.run([FFMPEG, "-y", "-f", "concat", "-safe", "0", "-i", lst,
                    "-vf", "fps=24,format=yuv420p", "-c:v", "libx264",
                    "-preset", "medium", "-crf", "20", silent], check=True)
    final = os.path.join(OUT, "kaoyan_matrix_AXB.mp4")
    subprocess.run([FFMPEG, "-y", "-i", silent, "-i", awav, "-c:v", "copy",
                    "-c:a", "aac", "-b:a", "128k", "-shortest", final], check=True)
    print(f"[mux] FINAL: {final}")


if __name__ == "__main__":
    FFMPEG = imageio_ffmpeg.get_ffmpeg_exe()
    stage = sys.argv[1] if len(sys.argv) > 1 else "all"
    if stage in ("tts", "all"): stage_tts()
    if stage in ("render", "all"): stage_render()
    if stage in ("mux", "all"): stage_mux()
