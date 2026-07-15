# 批量导出流程图（方管/钣金 STEP + DWG 展开）

```mermaid
flowchart TD
    A["用户触发命令
    (asm2export / export_step_square_tube / export_step_all_parts)"] --> B["function.cs 入口
    AsmBatchExportExpand() / AsmBatchStep() / AsmSquareTubeStep()"]

    B --> C["PerfTimingLog.BeginSession()"]
    C --> D["asm2do.run(swApp, swModel, callback)"]

    D --> E["[1] 从 BOM 缓存取零件列表
    asm2bom.GetLastBomParts()"]

    E --> F{"[2] 筛选零件
    keyword / sheetMetalOnly / pipePartsOnly?"}

    F -->|跳过| G["跳过非目标零件
    (不打开Doc, console输出跳过原因)"]
    F -->|通过| H["partsToProcess
    (去重, 按路径)"]

    H --> I{"[3] 循环处理每个零件
    for each part in partsToProcess"}

    I --> J["📊 [3a] OpenDoc6
    ⏱️ 计时: openSw
    输出: open=xxxms"]

    J --> K{"零件打开成功?"}
    K -->|失败| L["⚠️ 输出警告, continue"]

    K -->|成功| M{"[3b] 分类检查
    sheetMetal/pipe 过滤?"}

    M -->|跳过| N["📊 关闭零件
    ⏱️ ClosePartAfterProcessing
    (reload + closeDoc)
    输出: 跳过 + 耗时"]

    M -->|通过| O["[3c] 🎬 Action 回调执行
    (用户定义的操作)  ⏱️ actionSw 计时"]

    O --> P{"Action 类型?"}

    P -->|STEP导出| Q["📊 one2step.run()
    ├── clear_thread_hole  ⏱️ clearMs
    ├── SaveAs3(STEP)      ⏱️ saveMs
    └── ⏱️ 总耗时 stepMs
    输出: (clear=Xms save=Yms total=Zms)"]

    P -->|DWG导出| R["📊 exportdwg2_body.run()
    ├── prep: clear_hole/compress/sketch  ⏱️ prepMs
    ├── 循环每个钣金实体:
    │   ├── GetBodies2()
    │   └── exportfeature()
    │       ├── 查找 FlatPattern
    │       └── ExportToDWG()  ⏱️ 慢实体>200ms 单独输出
    │   ⏱️ loopMs
    ├── SuppressAllFlatPattern  ⏱️ cleanupMs
    └── ⏱️ 总耗时 totalMs (prep/X loop/Y cleanup/Z)"]

    P -->|K检查+DWG| S["📊 K检查 + DWG导出
    ├── checkk_factor.run()  ⏱️ kcheckMs
    └── exportdwg2_body.run()  ⏱️ dwgMs
    输出: K检查=Xms DWG=Yms exp=Z"]

    Q --> T
    R --> T
    S --> T

    T["[3d] 📊 ClosePartAfterProcessing
    ├── HidePartDocument()
    ├── ReloadOrReplace()  ⏱️ reloadMs  ⚠️ 常见瓶颈 (3-5s)
    ├── ActivateDoc3()     ⏱️ activateMs
    └── CloseDoc()         ⏱️ closeDocMs
    输出: close(r=Xms+doc=Yms)"]

    T --> U["📊 Console 输出每件耗时:
    [N/Total] partName 耗时 Xms (open=A action=B close=C) exp=D"]

    U --> V["PerfTimingLog.WriteRow('part', ...)
    → %AppData%/SolidWorksAddinStudy/perf_timing.log (TSV)"]

    V --> I

    I -->|循环结束| W["[4] 📊 汇总统计
    ├── 总耗时: batchSw.ElapsedMilliseconds
    ├── 打开合计: totalOpenMs
    ├── Action合计: totalActionMs
    ├── 关闭合计: totalCloseMs
    │   (Reload=totalReloadMs Activate=totalActivateMs CloseDoc=totalCloseDocMs)
    └── 跳过: skippedNonSheetMetal"]

    W --> X["PerfTimingLog.EndSession()"]

    X --> Y["[5] 结果处理
    ├── 复制到剪贴板
    └── BOM Excel (管件专用)"]

    style J fill:#e1f5fe
    style O fill:#fff3e0
    style Q fill:#e8f5e9
    style R fill:#fce4ec
    style S fill:#f3e5f5
    style T fill:#ffebee
    style U fill:#e0f2f1
    style W fill:#c8e6c9
```

## 瓶颈定位指南

根据新增的 Console 输出和 `perf_timing.log`，可以快速定位瓶颈:

| 瓶颈位置 | 输出关键字 | 典型慢因 |
|----------|-----------|---------|
| **打开零件** | `open=Xms` 偏大 | 网络路径/I/O、零件文件过大、缺少轻化模式 |
| **STEP 保存** | `save=Xms` 偏大 | 磁盘 I/O、复杂几何导出慢 |
| **DWG 导出循环** | `loop=Xms` 偏大 | 多实体钣金逐个展开、ExportToDWG 本身慢 |
| **关闭/重载** | `close(r=Xms)` 偏大 | `ReloadOrReplace` 从磁盘重载脏文档 ~3-5s/件 |
| **K 因子检查** | `K检查=Xms` 偏大 | checkk_factor 逐板厚检查 |

## 性能日志位置

每次批量操作的完整分步耗时写入:
```
%AppData%\SolidWorksAddinStudy\perf_timing.log
```
TSV 格式，可直接用 Excel 打开透视分析。
