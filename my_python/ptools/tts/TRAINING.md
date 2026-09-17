# 天津风 GPT-SoVITS 训练 · 使用说明（跨机器）

## ✅ 训练完成（2026-09-17）
- 在远程 192.168.1.10（WIN-OMD7FBORB2F，CPU）完成 60 epoch 全流程，产物已拉回本机：
  - `ptools/tts/amatsukaze_ckpt/amatsukaze-e60.ckpt`（GPT，155MB）
  - `ptools/tts/amatsukaze_ckpt/amatsukaze_e60_s1320.pth`（SoVITS，173MB）
- 验收: `ptools/tts/amatsukaze_ft_test.wav`（6.23s，微调模型合成）
- 已接入 `game_buddy/config.yaml`（gsv_gpt_model/gsv_sovits_model，gsv_character=amatsukaze），
  gsv_lite / say.bat 即用专属模型。
- 远程重训入口: `E:\code\code\my_python\launch_train.bat`（WMI 启动，断 SSH 不中断）

## 架构
- 训练仓库: `third_party/GPT-SoVITS/` —— 官方 RVC-Boss/GPT-SoVITS main 分支整树入库（含 2 处本地补丁，见文末）
- 编排脚本: `my_python/ptools/tts/train_amatsukaze.py` —— 路径全部自适应，阶段化驱动官方 prepare/train 脚本
- 常驻服务: `my_python/game_buddy/gsv_lite_server.py` —— `/train/start|status|stop`，推理训练共进程
- 模型线: **v2ProPlus**（32kHz、eres2net 说话人嵌入；GPT 底模 s1v3.ckpt；SoVITS 底模 s2Gv2ProPlus.pth）
- 预训练模型缓存: `~/.cache/gsv/`（可用环境变量 `GSV_CACHE` 覆盖）:
  - `s1v3.ckpt`(155MB)、`s2Gv2ProPlus.pth`(200MB)、`s2Dv2ProPlus.pth`(可选，判别器底模)
  - `chinese-hubert-base/`、`chinese-roberta-wwm-ext-large/`、`sv/pretrained_eres2netv2w24s4ep4.ckpt`
- 硬件: 无 GPU 也能跑（s2_train 在 Windows/CPU 自动走 gloo），但慢——本机实测 CPU:
  `s1 ≈ 2.2 分钟/epoch`、`s2 ≈ 4.4 分钟/epoch`，60 epochs 全流程约 6~7 小时
- SoVITS-D 底模: 各镜像均无 `s2Dv2ProPlus.pth` 可下（HF/ModelScope 均 404），当前判别器从零训练，
  28 条小数据影响有限

## 训练数据
- `ptools/tts/filelist_amatsukaze.txt`（入库）—— 28 条台词对照（名字|日文台词）
- `ptools/tts/download_voices.py`（入库）—— 从 kcwiki 拉取 `181-*.mp3` 到 `ptools/tts/`
- 本地生成、不入库: `amatsukaze_wav/`(32k wav)、`amatsukaze_data/`、`amatsukaze_train/`(特征+日志)、`amatsukaze_ckpt/`(模型)

## 远程机器部署（首次）
1. 从 git-pull-server pull 本仓库
2. 预训练模型放入 `~/.cache/gsv/`（两台机器间可直接拷，或从 HF/ModelScope 的 lj1995/GPT-SoVITS 下载）
3. `python ptools/tts/download_voices.py` 下载 28 条 mp3
4. venv 补装训练依赖（国内建议清华镜像）:
   `pip install -i https://pypi.tuna.tsinghua.edu.cn/simple ffmpeg-python matplotlib tensorboard`
   （ffmpeg CLI 也需在 PATH）
5. 对外开放常驻服务: `set GSV_LITE_HOST=0.0.0.0 && gsv_lite.bat 8790`（或 `python -m game_buddy.gsv_lite_server 0.0.0.0:8790`）

## HTTP 触发训练
```
POST /train/start  {"stage":"all"}   # stage: prep|get_text|get_hubert|get_semantic|s1|s2|all
GET  /train/status                  # {running, stage, rc, log, tail}
POST /train/stop
GET  /health                        # 含 train 字段
```
- 冒烟测试: 先给服务进程设 `GSV_EPOCHS=1` 环境变量再 start，能走通全流程再改回 60
- 训练日志: `ptools/tts/amatsukaze_train/train_<stage>.log`（status.tail 是末尾 3KB）

## 手动跑（不用 HTTP）
```bash
cd my_python
.venv/Scripts/python.exe ptools/tts/train_amatsukaze.py status   # 看产物状态
.venv/Scripts/python.exe ptools/tts/train_amatsukaze.py all      # 一键到底
```

## 产物与启用
- GPT:   `ptools/tts/amatsukaze_ckpt/amatsukaze-e60.ckpt`
- SoVITS: `ptools/tts/amatsukaze_ckpt/amatsukaze_e60_s*.pth`
- zero-shot 推理验证（无训练模型）: `ptools/tts/amatsukaze_test.wav` ✅ 已验证音色正确
- 训练完成后把上面两个文件路径填进 `game_buddy/config.yaml` 的 `gsv_gpt_model` / `gsv_sovits_model`，重启 gsv-lite 即用专属模型合成

## vendored 仓库相对官方 main 的本地补丁
1. `GPT_SoVITS/feature_extractor/cnhubert.py` —— `from_pretrained` 显式 `torch_dtype=torch.float32`。
   transformers v5 默认按 checkpoint dtype 加载，缓存的 chinese-hubert-base 是 fp16，CPU 前向直接报
   `expected scalar type Float but found Half`。
2. `GPT_SoVITS/prepare_datasets/2-get-sv.py` —— `torchaudio.load` 改 soundfile 读取。
   torchaudio 2.14 起音频解码依赖 torchcodec（Windows/CPU 上没有），纯 wav 场景 soundfile 等价替换。
3. `GPT_SoVITS/AR/data/data_module.py` —— `num_workers=0` 时不再传 `persistent_workers/prefetch_factor`
   （官方硬编码 16/True，与 0 worker 组合直接 ValueError；小数据集单进程更快）。
4. `GPT_SoVITS/tools/my_utils.py` —— gradio 改为可选导入（纯训练环境不需要为了 UI 告警装整个 gradio）。

## 经验教训（远程部署实测）
- kcwiki 的 mp3 直链在部分机器会返回 ~985 字节的错误页（反爬），`download_voices.py` 显示 OK 但文件是假的。
  校验方法：单文件应 >50KB；中招就直接从能下的机器拷 `181-*.mp3`。
- `1-get-text.py` **启动时无条件加载** roberta 的 tokenizer + BertModel——哪怕训练数据全是日语。
  所以 `~/.cache/gsv/chinese-roberta-wwm-ext-large/` 必须完整（含 pytorch_model.bin）。
- roberta 缺 sentencepiece/tiktoken 时 tokenizer 会回退转换失败，补装即可。
