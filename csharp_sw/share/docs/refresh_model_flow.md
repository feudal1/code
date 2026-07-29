# 刷新模型（零件出图状态）流程图

对应代码：`SolidWorksAddinStudy.Services.PartDrawingStatusService.RefreshFromAssemblyModel`

## 主流程

```mermaid
flowchart TD
    A[开始 RefreshFromAssemblyModel] --> B{swApp 为空?}
    B -->|是| C[返回错误: SolidWorks 未连接]
    B -->|否| D{assemblyModel 为空或不是装配体?}
    D -->|是| E[返回错误: 当前文档不是装配体]
    D -->|否| F{装配体未保存?}
    F -->|是| G[返回错误: 请先保存装配体]
    F -->|否| H[记录性能会话开始]
    H --> I[采集 BOM
CollectPartRowsForTaskPaneAsync]
    I --> J{BOM 为空?}
    J -->|是| K[结束会话并返回错误]
    J -->|否| L[构建 PartStatusInfo 列表]
    L --> M[展开 DWG 磁盘扫描
ApplyFromFlattenDwgDisk]
    M --> N[工程图 SLDDRW 文件状态检测
ApplyFromDisk]
    N --> O[出图状态收紧
ClampDrawnWhenSiblingEngineeringDrawingMissing]
    O --> P{runKFactorBatchCheck?}
    P -->|是| Q[K 因子批量检查
ApplyKCheckErrorsFromAsm2Do]
    P -->|否| R
    Q --> R{skipConfigWrite?}
    R -->|是| S[workflowSummary = 跳过写入配置]
    R -->|否| T[同步流程 XML
RunAfterBomMerge]
    T --> U[合并持久化标记
MergePersistedMarks]
    U --> V[保存项目快照
SaveSnapshot]
    V --> W[写出 latest JSON
WriteLatest]
    S --> X[索引预热
WarmIndex]
    W --> X
    X --> Y[记录刷新时间
TryRecordFirstRefresh]
    Y --> Z{generateThumbnails?}
    Z -->|是| AA[补全缺失缩略图
EnsureMissingThumbnails]
    Z -->|否| AB
    AA --> AB[结束性能会话]
    AB --> AC[返回 PartDrawingRefreshOutcome]
```

## 各阶段耗时记录

`RefreshFromAssemblyModel` 已通过 `PerfTimingLog` 在每个主要阶段写性能日志，日志文件默认位于：

```
%AppData%\SolidWorksAddinStudy\perf_timing.log
```

记录类别：

| 类别 | 说明 |
| --- | --- |
| `refresh_bom_collect` | BOM 采集总耗时 |
| `refresh_build_part_info_list` | 构建 `PartStatusInfo` 列表 |
| `refresh_expand_disk_scan` | 扫描「钣金\下料」等目录检测展开 DWG |
| `refresh_drw_file_status` | 检测同目录 `.slddrw` 是否存在 |
| `refresh_sanitize_drawn_status` | 按磁盘事实收紧「已出图」状态 |
| `refresh_k_factor_check` | K 因子批量检查（可选） |
| `refresh_config_write` | 流程 XML + 持久化标记 + 快照 + latest JSON |
| `refresh_warm_index` | 装配体索引预热 |
| `refresh_record_refresh` | 写入/更新刷新记录（首次 + 最近更新时间） |
| `refresh_missing_thumbnails` | 补全缺失缩略图（可选） |

`CollectPartRowsForTaskPaneAsync` 内部 additionally 记录以下子阶段（`bom_*` 前缀），便于定位 `refresh_bom_collect` 瓶颈：

| 类别 | 说明 |
| --- | --- |
| `bom_run_internal` | `run` 方法总耗时及明细汇总 |
| `bom_insert_table` | `InsertBomTable3` 创建/重建 BOM 表 |
| `bom_build_component_index` | `GetComponents` + 构建组件名称索引 |
| `bom_scan_dwg` | 预扫描 `钣金\` 等目录的 DWG 文件 |
| `bom_main_loop` | 遍历 BOM 表行并更新单元格 |
| `bom_category_compute` | 逐零件计算类别/规格尺寸（含缓存命中） |
| `bom_custom_prop_write` | 写入零件「数量」「所属装配体」等自定义属性 |
| `bom_delete_rows` | 删除被过滤的 BOM 行 |
| `bom_extract_rows` | 提取任务窗格行结果 |

## 常见耗时瓶颈

1. **BOM 采集**（`refresh_bom_collect`）：遍历装配体所有组件并读取属性，零件数量多时占主导。
2. **展开 DWG 磁盘扫描**（`refresh_expand_disk_scan`）：对每个零件递归扫描「钣金\下料」子目录；目录深、文件多时会显著变慢。
3. **缺失缩略图补全**（`refresh_missing_thumbnails`）：需要打开零件并保存 PNG，通常是最慢的可选步骤。
4. **K 因子批量检查**（`refresh_k_factor_check`）：逐件打开零件执行检查，只在 `asm2check` 类入口启用。

## 优化建议

- 若刷新慢且不需要缩略图，可调入口参数 `generateThumbnails: false`。
- 若仅需查看状态而不写配置，可调 `skipConfigWrite: true`。
- 分析 `perf_timing.log` 中 `total_ms` 列，找到占比最大的类别后再针对性优化。
- `refresh_bom_collect` 内部慢通常来自 `bom_category_compute`（逐零件遍历特征树、读取切割清单）。已加入 `BomCategoryCache`，按 `(零件路径, 配置名)` 缓存类别/规格尺寸/展开尺寸/材质等，并以零件文件最后修改时间作为失效键；首次刷新后同类零件再次刷新会直接命中缓存，显著降低耗时。
- 如需在大量修改零件后强制重新计算类别，可调用 `BomCategoryCache.ClearCache()` 或删除 `%AppData%\SolidWorksAddinStudy\bom_category_cache.json`。
