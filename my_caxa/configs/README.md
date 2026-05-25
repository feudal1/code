# 编译 / 调试配置

## 在 Visual Studio 里切换（推荐，类似 C# 配置下拉框）

打开 **`mycaxa.sln`**（不要只开 vcxproj），在工具栏左侧两个下拉框：

| 下拉框 | 选择 |
|--------|------|
| 解决方案配置 | **Debug VS2026** 或 **Debug VS2022** |
| 平台 | **x64** |

然后 **F5**：会自动用对应工具集（v145 / v143）并启动 `CAXA_HOST` 里的 `CDRAFT_M.exe`。

- **Debug VS2026** → `configs/VS2026-CAXA2015.props`
- **Debug VS2022** → `configs/VS2022-CAXA2015.props`

## 改 CAXA 路径或新增环境

编辑 `configs/*.props` 中的 `CAXA_HOST`，或复制一份新 props，并在 `mycaxa.sln` / `Directory.Build.props` 里增加对应配置名。

## 备用：BuildProfile.props

若仍用普通 **Debug | x64**，会读取 `BuildProfile.props` 里的 `BuildProfile` 名称。
