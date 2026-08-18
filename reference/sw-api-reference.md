# SolidWorks 插件 HTTP API 参考

## 接口地址

```
POST http://127.0.0.1:8789/api/sw-command-bridge
Content-Type: application/json
```

## 调用方式 (Python)

```python
import urllib.request
import json

def call_sw_api(action, **kwargs):
    """调用SW插件HTTP API"""
    data = {'action': action, 'suppressUserDialogs': True, **kwargs}
    req = urllib.request.Request(
        'http://127.0.0.1:8789/api/sw-command-bridge',
        data=json.dumps(data).encode(),
        headers={'Content-Type': 'application/json'}
    )
    with urllib.request.urlopen(req, timeout=60) as resp:
        return json.loads(resp.read())
```

## 常用 Actions

### 方程式相关

#### list_part_equations
列出当前零件的所有方程式。

```python
result = call_sw_api('list_part_equations')
# 返回: {success, message, equations: [{part, index, variable, value}], resolvedPartPath, resolvedPartName}
```

#### ai_create_equation
创建全局变量方程式。

```python
result = call_sw_api('ai_create_equation',
    variableName='离边',      # 变量名
    expression='60',          # 表达式（数字、公式、或 "D1@Sketch1"）
    applyNow=True             # 是否立即重建模型
)
# 返回: {success, message, equationIndex}
```

#### ai_link_dimension_to_equation
将尺寸关联到全局变量。

```python
result = call_sw_api('ai_link_dimension_to_equation',
    dimensionFullName='D2@草图1@零件名.Part',  # 尺寸全名
    variableName='离边',                       # 全局变量名
    applyNow=True
)
# 返回: {success, message, equationIndex}
```

#### ai_list_dimension_equation_links
列出尺寸与方程式的关联记忆。

```python
result = call_sw_api('ai_list_dimension_equation_links')
# 返回: {success, equationLinks: [...], equationLinkDbPath}
```

#### apply_fixed_beam_equations
应用固定梁尺寸值（自动计算离边、中心距、孔数）。

**规则（2026-08 起）**：只按尺寸名（总长、离边、孔数、中心距）写入；四个尺寸缺任意一个
→ **不执行任何尺寸值修改**，直接报错（`needsDimensionMapping: true`，前端打开 AI 尺寸映射），
不再回退到全局变量方程式。

```python
result = call_sw_api('apply_fixed_beam_equations',
    designLengthMm=3000,       # 设计总长(mm)
    centerDistanceMm=95,       # 链轮中心距(mm)，默认95
    toothKey='11'              # 齿型，默认11
)
# 返回: {success, fixedBeamEquationUpdates: [...]}
```

#### apply_part_equation
修改现有方程式值。

```python
result = call_sw_api('apply_part_equation',
    equationVariable='离边',   # 变量名
    equationValue='60',        # 新值
    applyNow=True
)
```

### 尺寸读取

#### ai_read_all_feature_dimensions
读取零件所有特征尺寸。

```python
result = call_sw_api('ai_read_all_feature_dimensions')
# 返回: {
#   success, message,
#   featureDimensions: [{
#     featureName,       # 特征名
#     featureTypeName,   # 特征类型
#     dimensionName,     # 尺寸名 (D1, D2, ...)
#     dimensionFullName, # 完整尺寸名 (D1@草图1@零件名.Part)
#     valueMm,           # 尺寸值(mm)
#     valueType,         # 类型 (线性/角度/直径/半径)
#     linkedVariableName # 已关联的变量名
#   }],
#   featureDimensionCount
# }
```

#### read_part_drawing_dimensions
读取零件出图尺寸记录。

```python
result = call_sw_api('read_part_drawing_dimensions',
    limit=500,      # 返回条数上限
    search='关键词'  # 搜索关键字
)
```

### 文档操作

#### get_active_document_path
获取当前活动文档路径。

```python
result = call_sw_api('get_active_document_path')
# 返回: {success, activeDocumentPath, activeDocumentExtension, activeDocumentFileName}
```

#### open_document
打开SW文档。

```python
result = call_sw_api('open_document',
    documentPath='E:\\path\\to\\part.SLDPRT'
)
```

#### close_documents
关闭文档。

```python
result = call_sw_api('close_documents',
    documentPaths=['E:\\path\\to\\part1.SLDPRT', 'E:\\path\\to\\part2.SLDPRT']
)
```

### 装配体操作

#### get_bound_assembly
获取绑定的装配体路径。

```python
result = call_sw_api('get_bound_assembly')
```

#### set_bound_assembly
设置绑定装配体。

```python
result = call_sw_api('set_bound_assembly',
    assemblyPath='E:\\path\\to\\assembly.SLDASM'
)
```

#### capture_assembly_equations
捕获装配体方程式。

```python
result = call_sw_api('capture_assembly_equations')
```

#### list_assembly_face_semantics
列出装配体面语义（面角色分类）。

```python
result = call_sw_api('list_assembly_face_semantics',
    includeInternal=True,      # 包含内表面/孔壁
    minAreaMm2=5,              # 面积下限(mm²)
    scopeComponentKeyword=''   # 过滤子装配体关键字
)
```

### 配合标注

#### read_mate_annotations_latest
读取配合标注。

```python
result = call_sw_api('read_mate_annotations_latest')
```

#### delete_mate_annotations
删除配合标注。

```python
result = call_sw_api('delete_mate_annotations',
    mateNames=['配合1', '配合2']
)
```

### 出图状态

#### refresh_part_drawing_status
刷新零件出图状态。

```python
result = call_sw_api('refresh_part_drawing_status')
```

#### update_part_drawing_dimension_quantity
更新尺寸记录数量。

```python
result = call_sw_api('update_part_drawing_dimension_quantity',
    recordId=123,
    quantity=2
)
```

#### export_part_drawing_dimensions_bom_excel
导出BOM到Excel。

```python
result = call_sw_api('export_part_drawing_dimensions_bom_excel',
    excelPath='E:\\output\\bom.xlsx'
)
```

### 其他

#### list_actions
列出所有可用actions。

```python
result = call_sw_api('list_actions')
```

#### list_commands
列出所有命令。

```python
result = call_sw_api('list_commands')
```

#### ping
测试连接。

```python
result = call_sw_api('ping')
```

#### get_plugin_host_info
获取插件信息。

```python
result = call_sw_api('get_plugin_host_info')
# 返回: {pluginHostMode, pluginVersion, pluginLoaderPath, pluginCorePath}
```

#### reload_plugin
热重载插件。

```python
result = call_sw_api('reload_plugin')
```

### 尺寸操作

#### rename_dimension
重命名尺寸的显示名称（标注名称）。

```python
result = call_sw_api('rename_dimension',
    dimensionFullName='D3@草图1',  # 尺寸全名
    newName='离边',                 # 新的显示名称
    applyNow=True                   # 是否立即重建
)
# 返回: {success, message, resolvedPartPath}
```

#### set_dimension_value
修改尺寸的值（单位：毫米）。

```python
result = call_sw_api('set_dimension_value',
    dimensionFullName='D3@草图1',  # 尺寸全名
    valueMm=42.5,                   # 新的尺寸值(mm)
    applyNow=True                   # 是否立即重建
)
# 返回: {success, message, resolvedPartPath}
```

**注意**: 尺寸全名格式为 `D3@草图1`（不含零件名后缀）

## 固定梁方程式计算规则

### 11齿链轮（中心距65-120mm）
- 公式: 总长 = 2×(离边+中心距) + 孔数×中心距
- 约束: 离边最大值 = 中心距

### 14齿链轮（中心距75-120mm）
- 公式: 同上
- 约束: 离边最大值 = 中心距

### 示例
```
总长3000，中心距95，孔数32
离边 = (3000 - 31×95) / 2 = 72.5
验证: 离边(72.5) ≤ 中心距(95) ✓
```

## BridgeResponse 通用字段

```json
{
  "success": true,
  "message": "操作成功",
  "resolvedPartPath": "E:\\path\\to\\part.SLDPRT",
  "resolvedPartName": "零件名"
}
```

## 错误处理

```python
def call_sw_api_safe(action, **kwargs):
    try:
        result = call_sw_api(action, **kwargs)
        if result.get('success'):
            return result
        else:
            print(f"操作失败: {result.get('message')}")
            return None
    except Exception as e:
        print(f"API调用异常: {e}")
        return None
```
