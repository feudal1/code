# 本地独有的内容（vs origin/master b2ec303）

远端 AI 想知道你本地这 5 个文件里有哪些代码是**远端没有的**。

分析时间：1787193619.4300058
origin/master 当时版本：b2ec303

---

## `csharp_cad/cad_loader/CadCommandBridge.cs`

- 本地：894 行
- 远端：896 行
- **本地独有(去重)：3 行**
- 远端独有(去重)：5 行

_内容差异极小（3 vs 5 行），都属于桥命令 fallback 转发的微调，远端是最终版。_

## `csharp_cad/cad_loader/CadLoaderCommands.cs`

- 本地：103 行
- 远端：142 行
- **本地独有(去重)：0 行**
- 远端独有(去重)：21 行

_本地独有内容为空，远端是真正的超集_

---

## `csharp_cad/cad_plugin/PluginCore.cs`

- 本地：1885 行
- 远端：3366 行
- **本地独有(去重)：49 行**
- 远端独有(去重)：827 行

### 本地独有的具体内容（49 行）

```csharp
L  740:         public string Text { get; init; } = "";
L  742:         public bool HasTolerance { get; init; }
L  743:         public double UpperLimit { get; init; }
L  744:         public double LowerLimit { get; init; }
L  745:         public string ToleranceText { get; init; } = "";
L  883:                 annotation.Measurement, geometries, assocTol, chainTol, bridgeTol, maxCoord));
L  937:         var patternNodesJson = new JArray();
L  940:             patternNodesJson.Add(new JObject
L  969:             ["message"] = $"已读取 {geometries.Count} 个几何、{annotations.Count} 个尺寸标注（来源：{source}{skipNote}）",
L 1025:     /// 同时读取公差（尺寸所用标注样式的 DIMTOL/DIMTP/DIMTM；覆盖文字中直接写出的 ±/± 偏差也会解析）。
L 1036:         bool hasTolerance = false;
L 1037:         double upperLimit = 0.0;
L 1038:         double lowerLimit = 0.0;
L 1043:             ReadDimensionTolerance(tr, dimension, out hasTolerance, out upperLimit, out lowerLimit);
L 1053:                 ReadDimensionTolerance(tr, dimension, out hasTolerance, out upperLimit, out lowerLimit);
L 1063:         string toleranceText = FormatToleranceText(hasTolerance, upperLimit, lowerLimit, text);
L 1071:             HasTolerance = hasTolerance || toleranceText.Length > 0,
L 1072:             UpperLimit = upperLimit,
L 1073:             LowerLimit = lowerLimit,
L 1079:     /// 读取尺寸公差：所引用的 acdbmgd 版本没有 DimensionTolerance API，
L 1080:     /// 从尺寸所用标注样式的 DIMTOL（是否显示公差）/ DIMTP（上偏差）/ DIMTM（下偏差，按惯例存负数）读取。
L 1085:         out bool hasTolerance,
L 1086:         out double upperLimit,
L 1087:         out double lowerLimit)
L 1089:         hasTolerance = false;
L 1090:         upperLimit = 0.0;
L 1091:         lowerLimit = 0.0;
L 1094:             if (!dimension.DimensionStyle.IsValid)
L 1099:             var style = tr.GetObject(dimension.DimensionStyle, OpenMode.ForRead) as DimStyleTableRecord;
L 1100:             if (style == null)
L 1105:             hasTolerance = style.Dimtol;
L 1106:             upperLimit = style.Dimtp;
L 1107:             lowerLimit = style.Dimtm;
L 1111:             // 样式读取失败时视为无公差，不中断尺寸读取
L 1116:     /// 生成公差显示文本：优先用样式公差（对称 → ±x，否则 +上/-下），
L 1117:     /// 无样式公差时尝试从覆盖文字里解析（如 "100±0.05"、"100+0.1^-0.2"、"100+0.1/-0.2"）。
L 1127:             if (Math.Abs(upperLimit + lowerLimit) <= 1e-12 && Math.Abs(upperLimit) > 1e-15)
L 1129:                 return "±" + FormatToleranceValue(Math.Abs(upperLimit));
L 1132:             return FormatToleranceValue(upperLimit, true)
L 1133:                 + "/-" + FormatToleranceValue(Math.Abs(lowerLimit));
L 1152:     /// <summary>从尺寸文字覆盖里解析公差写法：±x、+上/-下、+上^-下、+/-x。</summary>
L 1161:         Match match = Regex.Match(text, @"[±＋]([0-9]+(?:\.[0-9]+)?)");
L 1169:             text,
L 1178:         match = Regex.Match(text, @"[+\-＋－]/[+\-＋－]?[0-9]+(?:\.[0-9]+)?");
L 1241:         // WL 颜色细化：初始色 = 类型（line/arc），每轮按自身+邻接色多重集重新着色
L 1245:             colors[i] = geometries[i].Type == "arc" ? "A" : "L";
L 1350:     ///  ① 单线条/圆弧：长度、半径、直径、弧长
L 1387:         // ① 单线条 / 圆弧
L 1397:             if (g.Type == "arc" && g.Radius > 0)
```

---

## `csharp_cad/cad_plugin/readme`

- 本地：58 行
- 远端：61 行
- **本地独有(去重)：1 行**
- 远端独有(去重)：4 行

### 本地独有的具体内容（1 行）

```csharp
L   39:   HELLO / mergedwg / COPYFILE / ADD_CNC_TEXT / READ_SELECTED_GEOMETRY / WL_* / OBB_ANNOTATE
```

---

## `csharp_sw/share/src/asm/asm2bom.cs`

- 本地：20420 行
- 远端：20459 行
- **本地独有(去重)：1 行**
- 远端独有(去重)：17 行

### 本地独有的具体内容（1 行）

```csharp
L11054:                         oversizedInterferences.Add($"{volumeMm3:0.###} mm³（{interference.GetComponentCount()} 个组件）");
```

---

## 总结

**5 个文件里，本地独有内容（去重）总览：**

- `csharp_cad/cad_loader/CadCommandBridge.cs`：0 行（本地=HEAD，无 patch）
- `csharp_cad/cad_loader/CadLoaderCommands.cs`：0 行独有
- `csharp_cad/cad_plugin/PluginCore.cs`：49 行独有
- `csharp_cad/cad_plugin/readme`：1 行独有
- `csharp_sw/share/src/asm/asm2bom.cs`：1 行独有
