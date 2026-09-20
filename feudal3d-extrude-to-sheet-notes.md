# Feudal3D 凸台件转钣金 复刻经验（以 斜滚筒-无动力滚筒支撑板 为例）

> 2026-09-20 会话总结。任务：Feudal3D 工程 `斜动力滚筒600x1000x750` 里用凸台（nativeBodies 拉伸体）画的
> 「斜滚筒-无动力滚筒支撑板」，参照 SW 原零件（本身是钣金件）改为 f3d 钣金建模，并处理"应用卡死没保存"的后续。
> 结果：磁盘工程已是钣金版（工程内第 7 个钣金件），体积/bbox/网格/视觉四重验证通过，且已推送回 Electron 应用显示。

## 一、可复用的转换 SOP

1. **定位工程与零件**
   - f3d 工程在 `SW_DATA_DIR/feudal3d_projects/<装配名>.f3d.json`（本机 `C:\my_data`，环境变量 `SW_DATA_DIR`）。
   - `parts["…<零件名>.SLDPRT|配置"]`：`nativeBodies` = 凸台/拉伸体；`sheet` = 钣金。**同 key 替换，装配 `components[].transformSI` 一律不动**——sheet 几何直接在 SW 零件坐标系构建（plane 用恒等基准面），装配位置自动保持。
   - 工程文件是**紧凑 JSON**（无缩进），写入时保持 `JSON.stringify(doc)`。

2. **从 SW 取权威几何（命令桥在线时）**
   - 探活：`pipeRequest({action:'ping'})`（HTTP 127.0.0.1:8789，经 `my_typescript/scripts/sw-ai/pipeBridge.ts`）。
   - `export_feudal3d_exact_part`：`documentPath`（**必须反斜杠**，零件须已在 SW 打开）+ `destinationPath`（.step 必须尚不存在）→ 精确 STEP + 特征树（含每特征显示尺寸）+ 实体体积。特征树直接给出 SW 建模顺序（SMBaseFlange / EdgeFlange / HoleWzd / Fillet / LPattern…），f3d history 按此命名。
   - `capture_feudal3d_sheet_part`：反推钣金摘要（板厚/K/基体轮廓/法兰参数）。批量结果见 `C:\code\code\_tmp_sw_test\sheet-probe\all-sheets.json`（哪些件能按钣金复刻、哪些"折弯壁无法解析"一目了然）。

3. **FreeCAD 解析 STEP**（`"C:\Program Files\FreeCAD 1.1\bin\python.exe"`）
   - 逐面打印 `类型/面积/法向/参数`；**面面积可反推几何**：半圆柱面积=π·R·T、1/4 环面=(π/4)(R外²−R内²)、COM 偏移定圆心（半圆柱 2R/π、1/4 圆柱 0.9R）。
   - 本例结论：基体=40 宽矩形+R20 半圆头（中心 Ø9 孔）；前缘整边 90° 反向折弯、内 R1、法兰高 34.25（SW 外尺寸 40）；法兰 2×Ø5（M6 底孔）@x=±12.5 高 20.25；顶角 R3。
   - **写入前先做体积分解自检**：基体面积×T + 法兰面积×T + (π/4)((R+T)²−R²)×边宽 ≈ SW 体积（本例 19919.4 vs 19919.7）才继续。

4. **写工程**：先备份 `*.f3d.json.bak-<用途>-<时间戳>`（沿用既有命名链），再替换 `parts[key] = {bodies:1, sheet}`（删 nativeBodies）。

5. **验证四件套**
   - 重建网格算体积/bbox：`buildSheetGeometry(sheetSpecToSheetPart(工程里的 sheet))`（tsx 直接 import `src/feudal3dSheet.ts`）。体积差应 <0.1%，bbox 应逐轴相等。
   - 双向网格距离（FreeCAD + numpy 自己写点到三角形距离）：f3d 全部顶点→SW 实体应=0（无多余材料）；SW 面采样→f3d 网格平均 <0.05mm。**例外要会解释**：孔口内部采样点（f3d 正确为空）、折弯端盖环面（见下）。
   - 展开核对：`sheetFlatLayout` + Type4 公式（见下）。
   - 渲染对照：离屏 Electron+THREE（参考 `scripts/render-unpowered-overlay.mjs` + preload）：SW 网格灰色实体 + f3d 网格红色线框，俯/侧/前/等轴四视图叠加，错位一眼可见。

## 二、f3d 钣金数据模型要点（写 sheet 前必读）

- `plane`（origin/x/y/n）+ `dir`：基体零偏移面在 plane 上，材料沿 `n×dir` 方向厚 T。`dir:-1` = 基体顶面 z=0、材料向下。
- `contour`：任意折线环，弧一律密集折线（本例 R20 半圆 2°/段=89 点、孔 96 段）。两种绕向都支持（outward2 自动判）。
- 边线法兰 `flanges[]`：
  - `edgeIndex i` 指基体边 `pts[i]→pts[i+1]`，**u=0 在 pts[i]**；法兰孔/自定义轮廓用局部坐标 (u,v)，**v 自折弯切线起量**（本例孔 v=20.25−1=19.25）。
  - `length`=切线到端（外尺寸=length+OSSB）；`reverse:true` 时折弯**外弧自基板底面起**：内 R=`radius`、外 R=`radius+T`（本例内 R1/外 R5.75，与 SW 实测吻合）。
- `history[]`（与 SW 特征一一对应，供特征树点选高亮）：
  - `cut` + `diameter`：把 `holes[{regionId,index}]` 引用的种子环**重生成标准 96 段圆**（种子环只管位置）；
  - `fillet` + `regions=[法兰id]`：把该法兰轮廓**重生成顶角圆角标准形**（法兰 contour 存平矩形即可，width 取 max u）；
  - region 0=基体，其余=法兰 id。
- **展开（Type4 下料）腿长基准**：A′=基体腿长+OSSB 外伸到虚拟尖角，总长=A′+B−BD（BD 查表：T4.75→8.4）。本例 72.25+5.75+40−8.4=109.6，别混用"不含外伸的 A"算出 103.85。
- 引擎已知简化：`bendSector` 折弯端盖只在 θ=0 生成扁四边形（环面不填充）——**所有钣金件一致**，不影响体积/展开/显示，验证时按已知例外排除。

## 三、踩坑记录

| 坑 | 规避 |
|---|---|
| Git Bash heredoc 吃反斜杠，TS 里 `C:\工作\…` 变成 `C:工作…` | 路径用正斜杠 + 代码里 `split('/').join(String.fromCharCode(92))`；或用 node 生成脚本文件 |
| `export_feudal3d_exact_part` 报"需要已有的 SLDPRT 路径"/"尚未解析" | 前者=路径被吃斜杠；后者=正斜杠过 File.Exists 但过不了 `GetOpenDocumentByName`，**必须反斜杠**且零件已在 SW 打开 |
| `npx tsx -e "内联代码"` 在此 shell 下输出静默丢失 | 一律写 `.mts` 脚本文件再 `npx tsx xx.mts` |
| FreeCAD 1.1 API：无 `Part.Triangle`、`Mesh` 无 `getPointToPointDistance`、`addFacets` 不收索引三元组 | `Mesh.Mesh([[9 个坐标],…])`；距离自己 numpy 向量化（重心坐标判内部+三边距离） |
| 点到三角形距离 einsum 写错广播 | 模式是 `'nmj,mj->nm'`（批次×三角形），别抄成 `'nvj,mj->nvm'` |
| **"改完没保存"**：装配页快照存 **IndexedDB**（restore()），改磁盘 .f3d.json 应用不会自动读 | 磁盘文件才是权威；改完必须"推送进应用"（见下）。装配重建 142 组件主线程同步跑会卡十几秒，不是死机，别杀进程 |
| 推送整工程后 GET 探测队列把快照弹掉 | `/api/feudal3d-assembly-open` 的 **GET 会取走并清空队列**（页面 2s 轮询也在抢）；POST 后别用 GET 查状态，用截图确认 |
| curl 下载 Read 工具回传的含中文/反斜杠 CDN URL 失败 | 本地取证直接 `cp` 成 ASCII 文件名 |

## 四、把状态推送回 Electron 应用（chat-proxy，经 Vite 5173 代理）

- **单零件（本次验证有效）**：
  1. `PUT /api/feudal3d-document`，body=`{v:1, savedAt, workspace:"sheet", partName, thickness, kFactor, dir, sheet, …}`（类型见 `src/feudal3dDocument.ts` 的 `Feudal3dDocument`）→ 落盘 `feudal3d_last.json`；
  2. `POST /api/feudal3d-view`，body=`{command:"reloadLast"}` → 应用切到钣金页装载该件。
- **整工程**：`POST /api/feudal3d-assembly-open`，body=`{snapshot:<f3d.json 全文>}`（format 必须是 feudal3d-assembly-2）→ 页面轮询后自动打开装配。多窗口同源时可能被隐藏窗口消费（IndexedDB 同源共享，通常仍会生效）；不确定就让用户在装配页「打开项目」选磁盘文件，最稳。
- **取证/断言**：`GET /api/feudal3d-view?format=json`（≤22s 长轮询）→ 回传 `debug`（thickness/totalVertices/contour 头两点/法兰数）可**程序化断言**当前装载的就是目标零件（本例 5940 顶点与离线构建完全一致）；图片在 `C:\my_data\feudal3d_view.png`。
- 命令队列还支持：`demoSheet` / `reloadPage` / `selectFeature:<id>` / `fitFeature:<id>` / `clearFeatureSelection`（`src/feudal3dViewSync.ts`）。

## 五、本次产物与现状

- 工程：`C:\my_data\feudal3d_projects\斜动力滚筒600x1000x750.f3d.json`（目标件已钣金化；备份 `…bak-unpowered-support-1789902597406`）。工程内钣金件 7 个：左/右滚筒支撑架1050、挡料轮支撑板底座、斜滚筒链条护板1050-改直、连接支架板、连接梁端板、无动力滚筒支撑板。仍是凸台的钣金类零件（伺服电机固定底板等）是 SW 侧提取时就判定"折弯壁无法解析"的，见 all-sheets.json 的 warnings。
- 可复用脚本（`my_typescript/scripts/`）：`convert-unpowered-support.mts`（几何构建+备份+写入+体积断言，改成参数化可转下一个件）、`check-flat-layout.mts`（展开核对）、`push-sheet-doc.mts` / `push-project.mts`（推送应用）、`render-unpowered-overlay.mjs`+preload（四视图叠加渲染）。
- 验证物（`C:\code\code\_tmp_sw_test\sheet-probe\`）：`无动力滚筒支撑板-exact.step`、`…-feature-tree.json`、`…-对比.png`（左右对照）、`overlay-check.png`（叠加线框）、`…-应用截图.png`（应用内确认）。
- 验证数字：体积 19919.0 vs SW 19919.7 mm³（0.004%）；bbox 逐轴相等；f3d 顶点→SW 表面最大 0.0000mm；SW 采样平均偏差 0.025mm；展开 40×109.6 符合 Type4。
