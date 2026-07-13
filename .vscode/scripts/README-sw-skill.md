# SW 技能总入口（脱离 Cursor 也能用）

本目录的两个文件给**任何能跑 PowerShell / 读 JSON 的工具**用，不依赖 Cursor 规则。

## 文件

| 文件 | 用途 |
|------|------|
| `sw-skill.ps1`         | 单脚本总入口，5 个子命令 |
| `sw-skill-router.json` | 路由表，**单独可读**；其他 Agent 可直接消费这份 JSON |
| `sw-bridge-request.ps1`| 已有的桥调用脚本（被 `sw-skill.ps1` 调用） |

## 用法

```powershell
# 0. 加到 PATH 后任意位置都能用，否则用绝对路径
$env:PATH += ";Z:\.vscode\scripts"

# 1. 探活
sw-skill ping

# 2. 列所有桥接 action（自动转发到 SW 桥）
sw-skill actions
sw-skill actions --keyword 链传动

# 3. 列仓库里所有 calc_*.py / explain_*.py（离线可用，桥挂了也行）
sw-skill scripts
sw-skill scripts --keyword 链节

# 4. 一句话路由（推荐）—— 关键词匹配 → 输出可执行命令
sw-skill ask "算电机垂直距离"
sw-skill ask "133中心距 44节 算垂直距离"
sw-skill ask "写固定梁方程式"
sw-skill ask "批量标注喷漆件"

# 5. 打整张路由表（离线）
sw-skill routes
```

## 给其它 Agent 的最小协议

任何 Agent（Claude Code / Copilot / Codex / 自家脚本）只要能：
1. **读 `Z:\.vscode\scripts\sw-skill-router.json`**（无副作用，纯 JSON）
2. **跑 PowerShell** 或 **HTTP POST 到 `http://127.0.0.1:8789`**

就能完整使用本仓库的 SW 技能。

### 推荐流程（Agent 侧伪代码）

```text
1. 读 sw-skill-router.json（缓存或每次读都行）
2. 用户问 → 按 query_keywords_cn / _en 匹配
3. kind=bridge_action → POST 桥 /arguments
4. kind=python_script → 直接 python 执行
5. 不在路由表 → 调 sw-skill scripts 兜底扫
```

### 桥调用样例

```powershell
# 标准用法
& "Z:\.vscode\scripts\sw-bridge-request.ps1" '{"action":"list_actions"}'

# 带参数
& "Z:\.vscode\scripts\sw-bridge-request.ps1" '{"action":"calculate_chain_transmission","arguments":{"pitchCircleDiameterMm":44,"toothCount":11,"centerDistanceMm":133,"rangeStartMm":80,"rangeEndMm":150}}'
```

## 路由表扩展示例

往 `sw-skill-router.json` 的 `router` 数组里追加：

```json
{
  "id": "my_new_skill",
  "query_keywords_cn": ["我的关键词"],
  "query_keywords_en": ["my_keyword"],
  "kind": "bridge_action",
  "action": "my_new_action",
  "arguments_template": { "...": "..." },
  "needs_sw_open": false
}
```

kind 可选值：`bridge_action`（走 SW 桥） / `python_script`（直接 python 跑）。

## 跟 Cursor 规则的关系

| 文件 | 生效范围 |
|------|---------|
| `Z:\.cursor\rules\solidworks-plugin-bridge.mdc` | **仅 Cursor Agent**（`alwaysApply: true` 自动加载） |
| `Z:\.vscode\scripts\sw-skill.ps1` + `sw-skill-router.json` | **任何环境** — PowerShell / 其他 Agent / 手敲 |

两边内容同步更新；想加新技能时，**先改 JSON 路由表**（数据驱动），然后顺手同步规则里的关键词对照表。

## 维护者

- 路由表新增：编辑 `sw-skill-router.json`，新加一个 router 元素
- 路由表 schema 变化：同步 `sw-skill.ps1` 里的 `Get-SkillRouter` / `ask` 分支
- 测试：`sw-skill ping` → `sw-skill actions` → `sw-skill ask "test"`