# 拓扑零件类别训练

配合模板页「绑定零件类型 / 注册到拓扑库 / 导出训练集 JSON」的数据，用于训练零件类别分类器。

## 流程

1. 在 SolidWorks 配合模板页：对模板里每个零件 **注册到拓扑库**，再 **绑定零件类型**（如 `直滚筒固定梁-短`）。
2. 点击 **导出训练集 JSON**（或直接用 SQLite）。
3. 导出数据集并训练：

```bash
cd my_python
python -m ptools.topology_skill.export_dataset
python -m ptools.topology_skill.train_part_classifier
```

## 环境

```bash
pip install scikit-learn
```

## 默认路径

- 拓扑库：`E:\my_data\topology_labels.db`
- 插件导出：`%AppData%\SolidWorksAddinStudy\topology_training_export.json`
- 数据集：`my_python/ptools/topology_skill/data/part_category_dataset.json`
- 模型：`my_python/ptools/topology_skill/models/part_category_classifier.pkl`

## 推理

```bash
python -m ptools.topology_skill.predict_part_category --features-json sample.json
```

`sample.json` 需包含 `features` 字典（与训练集相同 WL 特征名）。
