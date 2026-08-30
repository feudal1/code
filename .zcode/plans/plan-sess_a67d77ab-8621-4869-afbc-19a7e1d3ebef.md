1. 新增 `my_python/ptools/blender_skill/model_fix.py`，集中生成发送给 Blender 的修复代码：
   - 记录当前场景中的 mesh/armature 对象；
   - 找到目标 armature（优先本次 PMX 导入新增的骨架，否则使用当前 CATS 场景骨架）；
   - 确保存在 mesh，并设置 active object、选择状态和 `scene.armature`；
   - 调用 CATS 0.19 的真实操作符 `bpy.ops.cats_armature.fix()`；
   - 检查返回值，返回 `status`、修复数量和 warnings；CATS 不可用或没有有效模型时给出明确错误，不调用不存在的 API。

2. 修改 `import_pmx.py`：
   - 使用 `json.dumps` 安全嵌入文件路径；
   - 导入前后识别新增对象；
   - 保留现有缩放行为，但改为对本次导入对象处理；
   - 导入成功后自动执行一次 CATS model fix；
   - 返回导入和修复的组合结果，修复失败时保留导入结果并返回 warning，而不是掩盖模型已导入的事实。

3. 修改 `blender_commands.py`：
   - 新增 `blender:model-fix` 命令，调用独立修复逻辑；
   - 保留无参数时对当前场景模型修复的能力，并支持通过命令桥执行；
   - 让 `import-pmx [可选路径]` 支持路径参数，便于自动化调用。

4. 更新 README：明确 PMX 依赖 CATS、导入后自动执行修复、独立修复命令及返回状态；说明 CATS 修复会修改骨架/权重并支持 Blender Undo，建议先保存副本。

5. 验证：运行 Python 编译、mock `bpy` 的代码生成/能力检查、命令注册检查；重新生成 `blender_server.zip`（本次模型修复逻辑运行在远程 `/exec` 代码中，不需要额外插件依赖），并报告真实 Blender/CATS GUI 未执行的部分。