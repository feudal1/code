# 工作项目助手 - 安装指南

## 概述

工作项目助手提供两种安装方式：

1. **开发者安装**：使用 `install_and_register.ps1` 脚本，从源代码构建并安装
2. **分发包安装**：使用 `build_distribution.ps1` 脚本生成可分发的ZIP安装包

## 方式一：开发者安装（从源代码）

`install_and_register.ps1` 是一个自动化安装脚本，可以一键完成以下操作：

1. **构建项目**：编译 AutoCAD 插件、SolidWorks 插件和插件加载器
2. **注册 DLL**：将插件注册到系统注册表
3. **创建快捷方式**：在桌面创建工作项目助手的快捷方式图标

## 使用方法

### 前置要求

- Windows 操作系统
- .NET Framework 4.8 或更高版本
- .NET SDK（用于构建项目）
- 管理员权限（用于注册DLL）
- 可选：AutoCAD 安装（用于CAD插件）
- 可选：SolidWorks 安装（用于SW插件）

### 安装步骤

1. **以管理员身份运行 PowerShell**
   
   右键点击 PowerShell，选择"以管理员身份运行"

2. **导航到项目目录**
   
   ```powershell
   cd e:\code\code
   ```

3. **执行安装脚本**
   
   ```powershell
   .\install_and_register.ps1
   ```

   如果遇到执行策略限制，先运行：
   ```powershell
   Set-ExecutionPolicy -ExecutionPolicy Bypass -Scope Process
   ```

4. **等待安装完成**
   
   脚本会自动执行以下步骤：
   - 构建 AutoCAD 插件（csharp_cad\cad_plugin）
   - 构建 SolidWorks 插件（csharp_sw\sw_plugin）
   - 构建 SolidWorks 插件加载器（csharp_sw\sw_plugin_loader）
   - 注册 AutoCAD 插件到注册表
   - 注册 SolidWorks 插件
   - 在桌面创建快捷方式

## 安装内容

### 构建的项目

- **AutoCAD 插件**：`csharp_cad\cad_plugin\bin\Release\net48\cad_plugin.dll`
- **SolidWorks 插件**：`csharp_sw\sw_plugin\bin\Release\net48\core\sw_plugin.dll`
- **SW 插件加载器**：`csharp_sw\sw_plugin_loader\bin\Release\net48\sw_plugin_loader.dll`

### 注册表修改

- **AutoCAD**：在 `HKLM\SOFTWARE\Autodesk\AutoCAD` 下为每个安装的版本创建注册项
- **SolidWorks**：通过现有的 `sw_plugin_loader\register_addin.ps1` 进行注册

### 桌面快捷方式

安装完成后，桌面会创建以下快捷方式：

- **工作项目助手-CAD**：启动 AutoCAD（如果已安装）
- **工作项目助手-SW**：启动 SolidWorks（如果已安装）
- **工作项目助手-项目目录**：打开项目源代码目录

## 故障排除

### 构建失败

如果构建失败，请检查：

1. 是否安装了 .NET SDK
   ```powershell
   dotnet --version
   ```

2. 项目依赖是否完整
   ```powershell
   dotnet restore
   ```

### 注册失败

如果注册失败，请确保：

1. 以管理员身份运行脚本
2. .NET Framework 4.8 已安装
3. CAD 或 SolidWorks 已正确安装

### 快捷方式未创建

如果快捷方式未创建，可能是因为：

1. 未找到 AutoCAD 或 SolidWorks 的可执行文件
2. 桌面路径不可访问

## 手动操作

如果自动脚本出现问题，可以手动执行以下步骤：

### 手动构建

```powershell
# 构建 CAD 插件
cd csharp_cad\cad_plugin
dotnet build -c Release

# 构建 SW 插件
cd ..\..\csharp_sw\sw_plugin
dotnet build -c Release

# 构建 SW 插件加载器
cd ..\sw_plugin_loader
dotnet build -c Release
```

### 手动注册

```powershell
# 注册 CAD 插件
cd csharp_cad\cad_plugin
.\register.ps1

# 注册 SW 插件
cd ..\..\csharp_sw\sw_plugin_loader
.\register_addin.ps1
```

## 卸载

如需卸载插件，可以手动运行卸载脚本：

```powershell
# 卸载 CAD 插件
cd csharp_cad\cad_plugin
.\unregister.ps1

# 卸载 SW 插件
cd ..\..\csharp_sw\sw_plugin_loader
.\unregister_addin.ps1
```

## 注意事项

1. 脚本需要管理员权限来修改注册表
2. 确保 .NET Framework 4.8 已安装
3. 如果未安装 AutoCAD 或 SolidWorks，相应的插件注册会跳过
4. 首次运行可能需要较长时间来下载 NuGet 包

## 技术支持

如有问题，请检查：
- PowerShell 执行策略
- .NET SDK 和 .NET Framework 版本
- 管理员权限
- CAD/SolidWorks 安装状态

---

## 方式二：分发包安装（ZIP安装包）

### 构建分发包

使用 `build_distribution.ps1` 脚本生成可分发的ZIP安装包：

```powershell
cd e:\code\code
.\build_distribution.ps1
```

默认会同时构建并打包 `my_typescript` 的 TypeScript/Electron 产物。若需要加入外部 DLL 插件，使用插件清单：

```powershell
.\build_distribution.ps1 -PluginManifest .\dll-plugins.example.json
```

清单中的 `source` 可以是 DLL 文件或输出目录；`include`/`exclude` 控制复制文件，`registerScript` 和
`unregisterScript` 是可选的安装/卸载脚本。插件会被放到包内 `plugins/<id>/`，并在安装时自动调用注册脚本。
未知 DLL 不会被强制注册，插件提供者应自行实现对应宿主（AutoCAD、SolidWorks 等）的注册逻辑。

脚本会执行以下操作：

1. **构建所有项目**：编译CAD插件、SW插件和加载器
2. **复制文件**：将编译好的DLL和依赖文件复制到临时目录
3. **生成安装脚本**：创建 `install.ps1` 和 `uninstall.ps1`
4. **打包压缩**：生成ZIP格式的分发包

### 分发包内容

生成的ZIP包包含：

- `cad_plugin/` - AutoCAD插件文件
  - `cad_plugin.dll` - 主插件DLL
  - 依赖DLL文件
  - `register.ps1` - 注册脚本
  - `unregister.ps1` - 卸载脚本
- `sw_plugin/` - SolidWorks插件文件
  - `sw_plugin.dll` - 主插件DLL
  - `sw_plugin_loader.dll` - 插件加载器
  - 依赖DLL文件
  - 模板文件（.DRWDOT, .prtdot等）
  - `register_addin.ps1` - 注册脚本
  - `unregister_addin.ps1` - 卸载脚本
- `install.ps1` - 一键安装脚本
- `uninstall.ps1` - 一键卸载脚本
- `README.txt` - 安装说明文档
- `typescript/` - 已编译的 TypeScript/Electron 前端与主进程
- `plugins/` - 外部 DLL 插件及其可选注册脚本

### 用户安装步骤

1. **解压ZIP文件**
   - 将生成的ZIP文件解压到任意目录

2. **运行安装脚本**
   - 右键点击 `install.ps1`
   - 选择"使用PowerShell运行"
   - 或在PowerShell中运行：
     ```powershell
     .\install.ps1
     ```

3. **完成安装**
   - 脚本会自动注册插件到系统
   - 在桌面创建快捷方式

4. **启动 TypeScript/Electron 前端（首次）**
   ```powershell
   cd typescript
   npm ci
   npm run electron:start
   ```
   也可以直接双击 `typescript\run-electron.bat`。不要直接双击 `dist-electron\main.js`，否则 Windows 会用 Windows Script Host 打开它。

### 用户卸载步骤

1. 运行 `uninstall.ps1`
2. 确认卸载操作
3. 手动删除安装目录

### 分发优势

- **无需源代码**：用户不需要.NET SDK或源代码
- **简单安装**：用户只需运行一个脚本
- **独立部署**：包含所有必要的依赖文件
- **易于分发**：ZIP文件便于传输和存储

### 分发包位置

分发包生成在 `distribution/` 目录下：

```
e:\code\code\distribution\工作项目助手_vYYYYMMDD_HHMMSS.zip
```

### 版本管理

分发包文件名包含时间戳，便于版本管理：

- `工作项目助手_v20260706_185500.zip`
- `工作项目助手_v20260707_091230.zip`

### 自定义配置

如需修改分发包配置，编辑 `build_distribution.ps1` 中的以下参数：

```powershell
$version = Get-Date -Format "yyyyMMdd_HHmmss"  # 版本号格式
$packageName = "工作项目助手_v$version"         # 包名称
```

### 技术支持

如有问题，请检查：
- ZIP文件完整性
- PowerShell执行策略
- 管理员权限
- .NET Framework 4.8 安装状态
