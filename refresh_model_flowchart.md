# 刷新模型流程图（基于日志）

## 关键耗时
- **总耗时**: `412806 ms` (~6.86 min)
- **refresh_part_drawing_status**: `411429 ms` (~6.85 min)
- **递归扫描**: `9379` 个组件 / `369` 个子装配体

## 流程图

```mermaid
flowchart TD
    A[HTTP action=refresh_model_and_workflow] --> B[手动递归遍历组件]
    B -->|进入 369 个子装配体| B1[累计 9379 个组件]
    B1 --> C[缩略图候选去重]
    C --> D[101 个唯一候选<br/>零件 + 喷漆/外购子装配体]
    D --> E[自动备份 part_drawing_dimensions]
    E --> F[刷新模型补缺失缩略图]
    F -->|扫描 199 候选| G[处理候选]
    G --> G1[已有跳过 101]
    G --> G2[新生成 0]
    G --> G3[同名补全 0]
    G --> G4[条件跳过 0]
    G --> G5[失败 0]
    G1 & G2 & G3 & G4 & G5 --> H[性能日志记录<br/>refresh_part_drawing_status]
    H --> I[完成<br/>总耗时 412806 ms<br/>success=True]

    style B fill:#ffcccc
    style H fill:#ccffcc
```

## 瓶颈点
- **红色区域**：手动递归 `9379` 个组件/进入 `369` 个子装配体，是耗时主体
- **绿色区域**：写性能日志即代表 `refresh_part_drawing_status` 结束，几乎等于整个 HTTP 请求耗时
- 缩略图实际新增为 `0`，但为找候选仍遍历了近万个组件
