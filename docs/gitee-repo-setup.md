# 给本地目录建 Gitee 仓库并挂回主仓库（经验）

适用场景：某个目录已经有一堆代码（甚至已经跑起来了），但从来没 `git init`，主仓库里也没它的位置。
本文以 2026-12-12 把 `opencode-dashboard`、`cursor-dashboard` 从“裸目录”变成子模块的过程为准。

## 0. 前置检查

- 凭据：Gitee API token 在 `E:\code\gitee_token.txt` 第二行（32 位，已 gitignore，别外传）。
- SSH：`ssh -T git@gitee.com` 应回 `Hi feudal(@feudal_1)!`；远端统一用 `git@gitee.com:feudal_1/<name>.git`。
- 先确认这目录里没有密钥 / 日志 / 模型：`node_modules/`、`.local/`、`certs/`、`*.log`、`cookie.json` 这类必须在仓库自己的 `.gitignore` 里。
  扫一眼：`Select-String -Path <dir>\*.mjs -Pattern 'sk-[A-Za-z0-9]{10,}|api[_-]?key'`。

## 1. 建远端仓库（API）

```powershell
$token = (Get-Content E:\code\gitee_token.txt | Select-Object -Skip 1 -First 1).Trim()
$body = @{
  access_token = $token
  name         = 'my-project'
  description  = '一句话说明'
  private      = $false      # 默认公开；AGENTS.md 里的私有例外仓库必须 $true
  has_issues   = $true
  has_wiki     = $false
} | ConvertTo-Json

Invoke-RestMethod -Method Post -Uri 'https://gitee.com/api/v5/user/repos' `
  -Body $body -ContentType 'application/json'
```

成功返回 `full_name = feudal_1/my-project`。名字已存在会 400，直接沿用已有仓库即可（`git remote add` 后照常推）。

## 2. 本地初始化 + 首推

```powershell
cd E:\code\my-project
git init -b master          # Gitee 习惯用 master
git add -A
git commit -m "初始提交：<项目说明>"
git remote add origin git@gitee.com:feudal_1/my-project.git
git push -u origin master
```

分支用 `master`；提交信息用中文，第一行写清“是什么”，下面列 3–5 条要点（和主仓库其它仓库风格一致）。

## 3. 挂回主仓库当子模块

目录已存在且有 `.git` 时，`git submodule add` 会直接复用，不会重新 clone：

```powershell
cd E:\code
git submodule add git@gitee.com:feudal_1/my-project.git my-project
# 输出：Adding existing repo at 'my-project' to the index
```

配套三件事：

1. 根 `.gitignore` 里如果之前 ignore 了这个目录，**删掉那一行**（否则 submodule add 会拒绝）。
2. `AGENTS.md` 的仓库表补一行：路径 + 端口 + 内容 + 自验命令。
3. 提交推送：

```powershell
git add .gitignore AGENTS.md .gitmodules my-project
git commit -m "新增 my-project 子模块"
git pull --rebase --autostash
git push
```

## 4. 校验

```powershell
git submodule status | Select-String my-project   # 行首应是空格，不是 +
git ls-tree HEAD -- my-project                     # 记录的 commit
git -C my-project rev-parse HEAD                   # 应一致
git status --porcelain                             # 父仓库不该再有 ?? my-project/
```

## 5. 踩过的坑

- **`git add -u <新目录>` 会失败**：`-u` 只处理已跟踪文件，报 `pathspec did not match`。
  分开写：`git add -u`（改过的）→ `git add <新目录>`（未跟踪的）。
- **PowerShell 把 git 的 stderr 当报错**：`remote: Powered by GITEE…`、`warning: LF will be replaced…` 都会显示成红字 `NativeCommandError`。
  判断成败看 `$LASTEXITCODE`，别用 `if ($?)` 或异常。
- **`Out-File -Encoding utf8` 在 PS 5.1 会加 BOM**：`git commit -F msg.txt` 后提交标题开头出现不可见的 ``。
  正确写法：
  ```powershell
  [IO.File]::WriteAllText($path, $text, (New-Object Text.UTF8Encoding($false)))
  ```
- **子仓库的 ` M` 不一定是指针变了**：父仓库里 ` M sub` 既可能是子仓库有未提交内容，也可能是指针落后；
  `git submodule status` 的 `+` 才是“HEAD 与索引里的 commit 不一致”。
- **未跟踪目录里的 `.gitignore` 有效**：`tools/tablet-audio-relay/.gitignore` 能挡掉 `node_modules/` 和 `certs/`，
  所以整个目录 `git add` 也不会把私钥带上去；但父仓库仍会显示 `??`，不想看到就把路径写进根 `.gitignore`。
- **`.gitignore` 混编码危险**：有的老文件里混了 GBK 行，UTF-8 读取会出现替换字符。
  这种文件只追加纯 ASCII 行（如 `# media (not tracked)` + 路径），别整体重写。
- **指针别“倒着走”**：给父仓库 `git add` 子模块前，先比较 `git ls-tree HEAD -- <sub>` 与子仓库 HEAD，确认是前进而不是回退。
- **不 force-push**：远端超前先 `git pull --rebase --autostash`，再 push。
- **公开/私有**：默认公开；`as`、`solidgai`、`stock-sim-qqbot`、`private-data` 是明确私有例外，即使笼统说“都开源”也不能动。

## 6. 五分钟速查

```powershell
# 1 建远端
$token=(Get-Content E:\code\gitee_token.txt)[1].Trim()
Invoke-RestMethod -Method Post -Uri 'https://gitee.com/api/v5/user/repos' -ContentType 'application/json' `
  -Body (@{access_token=$token;name='X';description='D';private=$false}|ConvertTo-Json)
# 2 本地首推
cd E:\code\X; git init -b master; git add -A; git commit -m "初始提交：X"
git remote add origin git@gitee.com:feudal_1/X.git; git push -u origin master
# 3 挂子模块
cd E:\code; git submodule add git@gitee.com:feudal_1/X.git X
git add .gitmodules X; git commit -m "新增 X 子模块"; git push
```
