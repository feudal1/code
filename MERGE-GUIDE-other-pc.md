# 另一台电脑：仓库同步与本地改动核对指南

> 生成时间：2026-08-20
> 适用对象：本地仍处于"14 个 modified + 4 个 untracked 未提交"状态的那台电脑。
> 核心结论：**远端（origin/master @ b2ec303）已包含这些本地改动的合并成品**（8-19~20 已做过 3-way 合并并推送），**不需要任何手工合并**。本指南只做核对与清理。

## 补充验证（2026-08-20 第二轮，主机器已完成）

那台电脑对 5 个文件做的"本地独有内容"diff（PluginCore.cs 49 行 / readme 1 行 / asm2bom.cs 1 行 / CadCommandBridge.cs 3 行），主机器已逐项对照远端版本确认：**全部是 8-19 合并前的旧实现残留，远端均有等价且更新的实现，无需合并**。证据：

- PluginCore.cs 公差读取（本地独有 49 行）→ 远端 `ReadDimensionTolerance`@L1612 为 **COM 优先 + 样式回退**（旧版只有样式回退），`FormatToleranceText`@L1735、WL 颜色细化@L1901、`chainTol`/`bridgeTol`@L925-930、`BuildPatternNodesJson`@L1134、读取消息@L1190 全部存在
- readme 命令列表行 → 远端 L39-42 为带编号括号 + 编号前缀清单的更新版
- asm2bom.cs 干涉格式化行 → 远端 L11090 已改用 `FormatInterferenceWithComponentNames`（列组件名），旧行被取代
- CadLoaderCommands.cs → 远端 142 行 > 本地 103 行，纯超集
- CadCommandBridge.cs → 远端是最终版

**注意：那台电脑本地的旧版文件（尤其 PluginCore.cs 1885 行）不得覆盖远端版本（3366 行）。**

## 第 0 步：前提验证（3 条命令，确认远端已含你的本地独有内容）

在仓库根目录的 PowerShell 中执行：

```powershell
git show origin/master:csharp_cad/cad_plugin/PluginCore.cs | Select-String -Pattern "ExecuteApplyPatternAnnotations" -Quiet
git show origin/master:csharp_cad/cad_loader/CadLoaderCommands.cs | Select-String -Pattern "1001_HELLO" -Quiet
git show origin/master:csharp_sw/share/src/asm/asm2bom.cs | Select-String -Pattern "FormatInterferenceWithComponentNames" -Quiet
```

- 三条都返回 `True` → 你的本地独有内容（标注推导引擎、7 个编号别名、干涉结果格式化）**全部已在远端**，直接走下面的简化流程。
- 任一返回 `False` → 该文件的本地内容确实还没进远端，按第 4 步的"有差异"分支处理。

## 第 1 步：备份 4 个 untracked

```powershell
New-Item -ItemType Directory -Force .git-pr-backup | Out-Null
Copy-Item .vscode\scripts\register-cad-plugin.ps1  .git-pr-backup\
Copy-Item .vscode\scripts\register-caxa-plugin.ps1 .git-pr-backup\
Copy-Item .vscode\scripts\register-sw-plugin.ps1   .git-pr-backup\
Copy-Item csharp_cad\cad_plugin\src\cad\obb_annotation.cs .git-pr-backup\
```

## 第 2 步：stash 14 个 modified

```powershell
git stash push -m "local-wip-backup"
```

## 第 3 步：拉取远端

```powershell
git pull
```

应快进到 `36e6f37`（untrack _tmp_scripts debug artifacts）。

## 第 4 步：对比备份与远端版本（只 4 个文件）

```powershell
git diff --no-index --stat .git-pr-backup\register-cad-plugin.ps1  .vscode\scripts\register-cad-plugin.ps1
git diff --no-index --stat .git-pr-backup\register-caxa-plugin.ps1 .vscode\scripts\register-caxa-plugin.ps1
git diff --no-index --stat .git-pr-backup\register-sw-plugin.ps1   .vscode\scripts\register-sw-plugin.ps1
git diff --no-index --stat .git-pr-backup\obb_annotation.cs        csharp_cad\cad_plugin\src\cad\obb_annotation.cs
```

- **register-*.ps1 三个**：预期无差异（远端 77/28/61 行 = 你本地的行数）→ 确认后删除备份，内容已进版本库。
- **obb_annotation.cs**：预期差约 20 行（本地 673 vs 远端 653）。逐行查看差异：

```powershell
git diff --no-index .git-pr-backup\obb_annotation.cs csharp_cad\cad_plugin\src\cad\obb_annotation.cs
```

  - 备份中有远端没有的**新代码** → 把该文件拷回工作区并提交推送：

    ```powershell
    Copy-Item .git-pr-backup\obb_annotation.cs csharp_cad\cad_plugin\src\cad\obb_annotation.cs
    git add csharp_cad/cad_plugin/src/cad/obb_annotation.cs
    git commit -m "obb_annotation: merge local additions"
    git push
    ```

  - 差异只是注释/空白/统计口径 → 直接删除备份即可。

## 第 5 步：处理 stash 的 14 个 modified

远端版本就是这些本地改动的合并成品（第 0 步已验证关键内容在远端）。**不需要 stash pop，直接丢弃**：

```powershell
# （可选）先浏览 stash 内容，确认没有漏掉的东西
git stash show -p stash@{0} | Out-String -Width 200 | Select-Object -First 60

# 确认无遗漏 → 丢弃
git stash drop
```

若你坚持 `git stash pop` 看冲突：出现冲突时**以远端为准**（远端已含同源合并结果），用：

```powershell
git restore --source=HEAD -- <冲突文件>
git add <冲突文件>
git commit
```

## 清理

```powershell
Remove-Item -Recurse -Force .git-pr-backup   # 确认备份已无用后
git status                                    # 期望：干净
```

## 备注

- `_tmp_scripts/` 已在远端 `.gitignore`（`36e6f37` 加入），本地相关文件不受 git 管理，无需处理。
- 这台"主机器"上还有两个 stash 残留（`stash@{0}` 含无效备份 `my_typescriptswxJRNL.BAK`、`stash@{1}` 为 7-14 旧 WIP），与本次同步无关，可保留。
