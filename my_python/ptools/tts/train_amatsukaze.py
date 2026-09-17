"""天津风 GPT-SoVITS (v2ProPlus) 训练编排。跨机器可用。

阶段:
  prep         MP3 -> WAV(32k) + amatsukaze_data/name2text.list
  get_text     1-get-text.py   -> 2-name2text.txt（音素+BERT）
  get_hubert   2-get-hubert-wav32k.py + 2-get-sv.py -> 4-cnhubert/5-wav32k/5-sv
  get_semantic 3-get-semantic.py -> 6-name2semantic.tsv
  s1           GPT 微调   -> amatsukaze_ckpt/amatsukaze-e*.ckpt
  s2           SoVITS 微调 -> amatsukaze_ckpt/amatsukaze_e*_s*.pth
  all          依次执行以上全部
  status       打印各阶段产物状态

路径全部相对本文件；预训练模型目录用环境变量 GSV_CACHE 覆盖（默认 ~/.cache/gsv）。
对应官方 webui 的调用方式：env 驱动 prepare_datasets/*，--config_file/--config 驱动 s1/s2，
分片产物（2-name2text-0.txt / 6-name2semantic-0.tsv）由本脚本合并成正式文件名。
"""
import argparse
import json
import os
import subprocess
import sys
from pathlib import Path

TTS = Path(__file__).resolve().parent                    # my_python/ptools/tts
REPO = TTS.resolve().parents[2] / "third_party" / "GPT-SoVITS"  # 官方仓库
GPT = REPO / "GPT_SoVITS"
DATA = TTS / "amatsukaze_data"
WAV = TTS / "amatsukaze_wav"
OPT = TTS / "amatsukaze_train"                           # 特征产物 + 日志
OUT = TTS / "amatsukaze_ckpt"                            # 模型产物
CACHE = Path(os.environ.get("GSV_CACHE", str(Path.home() / ".cache" / "gsv")))
VENV_PY = sys.executable

EXP = "amatsukaze"
VERSION = os.environ.get("GSV_VERSION", "v2ProPlus")  # 可选 v2（更小更快，GPT 主干通用无需重训）
LIST = DATA / "name2text.list"
EPOCHS = int(os.environ.get("GSV_EPOCHS", "60"))  # 冒烟测试可 GSV_EPOCHS=1
SAVE_EVERY = 5

BERT = CACHE / "chinese-roberta-wwm-ext-large"
CNHUBERT = CACHE / "chinese-hubert-base"
SV_CKPT = CACHE / "sv" / "pretrained_eres2netv2w24s4ep4.ckpt"
S1_PRETRAINED = CACHE / "s1v3.ckpt"
if VERSION == "v2":
    S2G_PRETRAINED = CACHE / "s2G2333k.pth"
    S2D_DEFAULT = CACHE / "s2D2333k.pth"
else:
    S2G_PRETRAINED = CACHE / "s2Gv2ProPlus.pth"
    S2D_DEFAULT = CACHE / "s2Dv2ProPlus.pth"
S2D_PRETRAINED = Path(os.environ.get("GSV_S2D", str(S2D_DEFAULT)))


def _s2_template() -> str:
    """官方 v2 的 SoVITS 训练模板就叫 s2.json，其余版本是 s2<版本>.json。"""
    return "s2.json" if VERSION == "v2" else f"s2{VERSION}.json"


def _require(*paths):
    missing = [str(p) for p in paths if not Path(p).exists()]
    if missing:
        raise SystemExit("缺少预训练/输入文件:\n  " + "\n  ".join(missing))


def _base_env():
    env = dict(os.environ)
    env["PYTHONPATH"] = os.pathsep.join(
        p for p in (str(GPT), str(REPO), env.get("PYTHONPATH", "")) if p
    )
    env["is_half"] = "False"
    env.setdefault("_CUDA_VISIBLE_DEVICES", "0")
    return env


def run(cmd, env=None):
    cmd = [str(c) for c in cmd]
    print("$ " + " ".join(cmd), flush=True)
    p = subprocess.run(cmd, env=env or _base_env(), cwd=str(REPO))
    if p.returncode != 0:
        raise SystemExit(f"FAILED rc={p.returncode}: {' '.join(cmd)}")


def _merge(src: Path, dst: Path):
    """官方 prepare 脚本按 i_part 落盘分片，webui 负责合并——这里做同样的事。"""
    if not src.exists():
        raise SystemExit(f"缺少分片产物: {src}")
    dst.write_text(src.read_text(encoding="utf-8").strip("\n") + "\n", encoding="utf-8")
    src.unlink()
    print(f"merged {src.name} -> {dst.name}")


def _dataset_env(with_wav_dir=True):
    env = _base_env()
    env.update({
        "inp_text": str(LIST),
        "inp_wav_dir": str(WAV) if with_wav_dir else "",
        "exp_name": EXP,
        "i_part": "0",
        "all_parts": "1",
        "opt_dir": str(OPT),
    })
    return env


def stage_prep():
    _require(TTS / "filelist_amatsukaze.txt", TTS / "download_voices.py")
    run([VENV_PY, TTS / "prep_amatsukaze.py"])


def stage_get_text():
    _require(LIST, BERT)
    env = _dataset_env()
    env["bert_pretrained_dir"] = str(BERT)
    run([VENV_PY, GPT / "prepare_datasets" / "1-get-text.py"], env)
    _merge(OPT / "2-name2text-0.txt", OPT / "2-name2text.txt")


def stage_get_hubert():
    _require(LIST, CNHUBERT, SV_CKPT)
    env = _dataset_env()
    env["cnhubert_base_dir"] = str(CNHUBERT)
    env["sv_path"] = str(SV_CKPT)
    run([VENV_PY, GPT / "prepare_datasets" / "2-get-hubert-wav32k.py"], env)
    if "Pro" in VERSION:  # v2Pro 系列还要提说话人嵌入
        run([VENV_PY, GPT / "prepare_datasets" / "2-get-sv.py"], env)


def stage_get_semantic():
    _require(LIST, S2G_PRETRAINED)
    env = _dataset_env(with_wav_dir=False)
    env["pretrained_s2G"] = str(S2G_PRETRAINED)
    env["s2config_path"] = str(GPT / "configs" / _s2_template())
    run([VENV_PY, GPT / "prepare_datasets" / "3-get-semantic.py"], env)
    _merge(OPT / "6-name2semantic-0.tsv", OPT / "6-name2semantic.tsv")


def stage_s1():
    import yaml

    _require(OPT / "2-name2text.txt", OPT / "6-name2semantic.tsv", S1_PRETRAINED)
    OUT.mkdir(parents=True, exist_ok=True)  # lightning 保存 e*.ckpt 时目录必须已存在
    with open(GPT / "configs" / "s1longer-v2.yaml", encoding="utf-8") as f:
        cfg = yaml.safe_load(f)
    cfg["train"].update({
        "epochs": EPOCHS,
        "batch_size": 4,
        "precision": "32",  # CPU 训练必须 32
        "save_every_n_epoch": SAVE_EVERY,
        "if_save_latest": True,
        "if_save_every_weights": True,
        "if_dpo": False,
        "half_weights_save_dir": str(OUT),
        "exp_name": EXP,
    })
    cfg["data"]["num_workers"] = 0
    cfg["pretrained_s1"] = str(S1_PRETRAINED)
    cfg["train_semantic_path"] = str(OPT / "6-name2semantic.tsv")
    cfg["train_phoneme_path"] = str(OPT / "2-name2text.txt")
    cfg["output_dir"] = str(OPT / "logs_s1")
    OPT.mkdir(parents=True, exist_ok=True)
    tmp = OPT / "tmp_s1.yaml"
    with open(tmp, "w", encoding="utf-8") as f:
        yaml.safe_dump(cfg, f, allow_unicode=True)
    env = _base_env()
    env["hz"] = "25hz"
    run([VENV_PY, GPT / "s1_train.py", "--config_file", tmp], env)


def stage_s2():
    _require(OPT / "2-name2text.txt", OPT / "6-name2semantic.tsv", S2G_PRETRAINED)
    OUT.mkdir(parents=True, exist_ok=True)
    with open(GPT / "configs" / f"s2{VERSION}.json", encoding="utf-8") as f:
        cfg = json.load(f)
    cfg["train"].update({
        "epochs": EPOCHS,
        "batch_size": 4,
        "fp16_run": False,
        "pretrained_s2G": str(S2G_PRETRAINED),
        "pretrained_s2D": str(S2D_PRETRAINED) if S2D_PRETRAINED.exists() else "",
        "if_save_latest": True,
        "if_save_every_weights": True,
        "save_every_epoch": SAVE_EVERY,
        "gpu_numbers": "0",
        "grad_ckpt": False,
    })
    cfg["model"]["version"] = VERSION
    cfg["data"]["exp_dir"] = str(OPT)
    cfg["s2_ckpt_dir"] = str(OPT)
    cfg["save_weight_dir"] = str(OUT)
    cfg["name"] = EXP
    cfg["version"] = VERSION
    OPT.mkdir(parents=True, exist_ok=True)
    (OPT / f"logs_s2_{VERSION}").mkdir(exist_ok=True)
    tmp = OPT / "tmp_s2.json"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(cfg, f, ensure_ascii=False, indent=2)
    run([VENV_PY, GPT / "s2_train.py", "--config", tmp])


def stage_status():
    def count(glob):
        return len(list(Path(glob[0]).glob(glob[1]))) if Path(glob[0]).exists() else 0

    print(f"REPO   : {REPO}  exists={REPO.exists()}")
    print(f"CACHE  : {CACHE}")
    print(f"wav    : {count((WAV, '*.wav'))} / wav dir {WAV}")
    if LIST.exists():
        print(f"list   : {len(LIST.read_text(encoding='utf-8').strip().splitlines())} 行")
    else:
        print("list   : 缺少", LIST)
    for name, path, min_n in (
        ("2-name2text.txt", OPT / "2-name2text.txt", 28),
        ("4-cnhubert", OPT / "4-cnhubert", 28),
        ("5-wav32k", OPT / "5-wav32k", 28),
        ("7-sv_cn", OPT / "7-sv_cn", 28),
        ("6-name2semantic.tsv", OPT / "6-name2semantic.tsv", 28),
    ):
        n = count((path.parent, path.name)) if path.suffix else count((path, "*"))
        ok = "OK " if n >= min_n else "缺 "
        print(f"{ok}{name}: {n}")
    print(f"产物目录 {OUT}:")
    if OUT.exists():
        for f in sorted(OUT.iterdir()):
            print("   ", f.name, f.stat().st_size if f.is_file() else "<dir>")


STAGES = {
    "prep": stage_prep,
    "get_text": stage_get_text,
    "get_hubert": stage_get_hubert,
    "get_semantic": stage_get_semantic,
    "s1": stage_s1,
    "s2": stage_s2,
}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("stage", choices=list(STAGES) + ["all", "status"])
    args = ap.parse_args()
    if args.stage == "status":
        stage_status()
        return
    if args.stage == "all":
        for fn in (stage_prep, stage_get_text, stage_get_hubert,
                   stage_get_semantic, stage_s1, stage_s2):
            print(f"\n===== {fn.__name__} =====", flush=True)
            fn()
        return
    STAGES[args.stage]()


if __name__ == "__main__":
    main()
