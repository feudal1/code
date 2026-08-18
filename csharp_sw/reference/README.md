# AI 工具索引

本目录存放 AI 可用的工具、接口和技能参考。

## 目录结构

```
reference/
├── README.md              # 本索引文件
├── sw-api-reference.md    # SolidWorks HTTP API 参考
├── sw_api_client.py       # SW API Python 客户端
├── freeCAD-api-reference.md   # (待添加) FreeCAD API 参考
└── ...
```

## SolidWorks 插件 API

**接口地址**: `http://127.0.0.1:8789/api/sw-command-bridge`

**快速开始**:
```python
from sw_api_client import SWApi

sw = SWApi()

# 列出当前零件方程式
result = sw.list_part_equations()

# 读取草图尺寸
result = sw.get_sketch_dimensions('草图1')

# 创建方程式
sw.ai_create_equation('离边', '60')

# 关联尺寸到方程式
sw.ai_link_dimension_to_equation('D2@草图1@零件名.Part', '离边')

# 应用固定梁尺寸值（缺任一尺寸名即报错，不回退方程式）
sw.apply_fixed_beam_equations(design_length_mm=3000, center_distance_mm=95)
```

**详细文档**: [sw-api-reference.md](./sw-api-reference.md)

## FreeCAD API

**接口地址**: `http://localhost:8000/` (XML-RPC)

**参考文件**: `E:\code\code\my_python\ptools\freecad_server\api_server.py`

## 使用说明

1. **确保 SW 插件已启动** - 需要先在 SolidWorks 中加载插件
2. **端口 8789** - 插件 HTTP 服务默认监听 8789
3. **suppressUserDialogs** - 调用时自动抑制弹窗，避免阻塞

## 常见问题

Q: 调用返回空结果？
A: 检查 SW 是否已打开零件/装配体文档

Q: 连接超时？
A: 确保插件已正确加载，端口 8789 未被占用
