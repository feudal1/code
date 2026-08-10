# build_distribution.ps1 - 构建分发包
# 用于生成可分发的工作项目助手安装包

param(
    # 可选的外部 DLL 插件清单。清单格式见 INSTALL_README.md。
    [string]$PluginManifest = "",
    # 客户端共用服务器根地址（应为本地服务器的局域网地址，如 http://192.168.1.100:8787）。空则读 distribution.client.env。
    [string]$ClientServerBaseUrl = "",
    # 可选：公开 Gist ID；客户端启动时据此读取服务器当前地址。
    [string]$ServerGistId = "",
    # 仅在不需要桌面前端时使用。
    [switch]$SkipTypeScript,
    # 不等待按键退出，供 Electron UI 调用。
    [switch]$NoWait
)

[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

$ErrorActionPreference = "Stop"

# 颜色输出函数
function Write-ColorOutput($ForegroundColor) {
    $fc = $host.UI.RawUI.ForegroundColor
    $host.UI.RawUI.ForegroundColor = $ForegroundColor
    if ($args) {
        Write-Host ($args -join ' ')
    }
    $host.UI.RawUI.ForegroundColor = $fc
}

function Write-Success { Write-ColorOutput Green @args }
function Write-Error { Write-ColorOutput Red @args }
function Write-Warning { Write-ColorOutput Yellow @args }
function Write-Info { Write-ColorOutput Cyan @args }

# 获取脚本所在目录（脚本放在项目根目录）
$scriptDir = $PSScriptRoot
$rootPath = $scriptDir

# 输出目录
$distDir = Join-Path $rootPath "distribution"
$tempBuildDir = Join-Path $distDir "temp_build"
$packageDir = Join-Path $distDir "package"

# 版本信息
$version = Get-Date -Format "yyyyMMdd_HHmmss"
$packageName = "工作项目助手_v$version"

# ---------- 客户端共用服务器环境变量 ----------
function Read-ClientConfigValueFromFile {
    param([string]$EnvFilePath, [string]$Name)
    if (-not (Test-Path -LiteralPath $EnvFilePath -PathType Leaf)) { return "" }
    foreach ($line in Get-Content -LiteralPath $EnvFilePath -Encoding UTF8) {
        $t = $line.Trim()
        if ($t.Length -eq 0 -or $t.StartsWith("#")) { continue }
        if ($t -match "^\s*$Name\s*=\s*(.+)\s*$") {
            return $Matches[1].Trim().Trim('"').Trim("'")
        }
    }
    return ""
}

function Read-ClientServerBaseUrlFromFile {
    param([string]$EnvFilePath)
    return Read-ClientConfigValueFromFile -EnvFilePath $EnvFilePath -Name "CLIENT_SERVER_BASE_URL"
}

function Read-ServerGistIdFromFile {
    param([string]$EnvFilePath)
    return Read-ClientConfigValueFromFile -EnvFilePath $EnvFilePath -Name "SERVER_GIST_ID"
}

$clientEnvFileInRepo = Join-Path $rootPath "distribution.client.env"
if ([string]::IsNullOrWhiteSpace($ClientServerBaseUrl)) {
    $ClientServerBaseUrl = Read-ClientServerBaseUrlFromFile -EnvFilePath $clientEnvFileInRepo
}
if ([string]::IsNullOrWhiteSpace($ServerGistId)) {
    $ServerGistId = Read-ServerGistIdFromFile -EnvFilePath $clientEnvFileInRepo
}
if ([string]::IsNullOrWhiteSpace($ClientServerBaseUrl) -and [string]::IsNullOrWhiteSpace($ServerGistId)) {
    throw "未配置本地服务器地址。请使用 -ClientServerBaseUrl http://<服务器局域网IP>:8787，或在 distribution.client.env 中设置 CLIENT_SERVER_BASE_URL。"
}
$ClientServerBaseUrl = $ClientServerBaseUrl.Trim().TrimEnd("/")
$ServerGistId = $ServerGistId.Trim()

# 写入 Windows 环境变量（安装时）+ 打包进 client.env；VITE_* 在构建时注入前端
$ClientEnvMap = [ordered]@{
    "WORK_PROJECT_SERVER_URL"     = $ClientServerBaseUrl
    "SW_DB_PROXY_FORWARD_URL"     = $(if ($ClientServerBaseUrl) { "$ClientServerBaseUrl/api/db-proxy-forward" } else { "" })
    "SW_USE_REMOTE_VECTOR_DB"     = $(if ($ClientServerBaseUrl) { "1" } else { "0" })
    "VITE_SERVER_GIST_ID"         = $ServerGistId
    "VITE_CHAT_API_URL"           = $(if ($ClientServerBaseUrl) { "$ClientServerBaseUrl/api/chat" } else { "" })
    "VITE_GRAPH_API_URL"          = $(if ($ClientServerBaseUrl) { "$ClientServerBaseUrl/api/graph" } else { "" })
    "VITE_TODO_API_URL"           = $(if ($ClientServerBaseUrl) { "$ClientServerBaseUrl/api/todo" } else { "" })
    "VITE_CHAT_HISTORY_API_URL"   = $(if ($ClientServerBaseUrl) { "$ClientServerBaseUrl/api/chat-history" } else { "" })
    "VITE_SW_QUEUE_PROXY_BASE"    = $ClientServerBaseUrl
}

Write-Info "客户端共用服务器: $ClientServerBaseUrl"
Write-Info "将写入环境变量: $($ClientEnvMap.Keys -join ', ')"
Write-Info ""

function Get-ClientEnvFileText {
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine("# 分发客户端环境（由 build_distribution.ps1 生成）")
    [void]$sb.AppendLine("# 安装时写入 Windows 用户/系统环境变量；Electron 启动时也会加载本文件")
    [void]$sb.AppendLine("CLIENT_SERVER_BASE_URL=$ClientServerBaseUrl")
    [void]$sb.AppendLine("SERVER_GIST_ID=$ServerGistId")
    foreach ($key in $ClientEnvMap.Keys) {
        [void]$sb.AppendLine("$key=$($ClientEnvMap[$key])")
    }
    return $sb.ToString()
}

function Copy-ExternalDllPlugins {
    param(
        [string]$ManifestPath,
        [string]$DestinationRoot
    )

    if ([string]::IsNullOrWhiteSpace($ManifestPath)) {
        return @()
    }
    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) {
        throw "DLL插件清单不存在: $ManifestPath"
    }

    $manifest = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
    if ($null -eq $manifest.plugins -or $manifest.plugins.Count -eq 0) {
        throw "DLL插件清单必须包含非空 plugins 数组: $ManifestPath"
    }

    $result = @()
    foreach ($plugin in @($manifest.plugins)) {
        $id = [string]$plugin.id
        $source = [string]$plugin.source
        if ([string]::IsNullOrWhiteSpace($id) -or [string]::IsNullOrWhiteSpace($source)) {
            throw "每个 DLL 插件必须提供 id 和 source"
        }
        if ($id -notmatch '^[a-zA-Z0-9._-]+$') {
            throw "DLL 插件 id 只能包含字母、数字、点、下划线和连字符: $id"
        }

        $sourcePath = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $ManifestPath) $source))
        $pluginDir = Join-Path $DestinationRoot $id
        New-Item -ItemType Directory -Path $pluginDir -Force | Out-Null
        $include = if ($plugin.include) { @($plugin.include) } else { @('*.dll', '*.json', '*.config', '*.ps1') }
        $exclude = if ($plugin.exclude) { @($plugin.exclude) } else { @('*.pdb') }

        if (Test-Path -LiteralPath $sourcePath -PathType Container) {
            Copy-DistributionFiles -SourceDir $sourcePath -DestDir $pluginDir -IncludePatterns $include -ExcludePatterns $exclude
        } elseif (Test-Path -LiteralPath $sourcePath -PathType Leaf) {
            Copy-Item -LiteralPath $sourcePath -Destination (Join-Path $pluginDir ([IO.Path]::GetFileName($sourcePath))) -Force
        } else {
            throw "DLL 插件 source 不存在: $sourcePath"
        }

        $register = [string]$plugin.registerScript
        $unregister = [string]$plugin.unregisterScript
        if ($register) {
            $registerPath = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $ManifestPath) $register))
            if (-not (Test-Path -LiteralPath $registerPath -PathType Leaf)) { throw "注册脚本不存在: $registerPath" }
            Copy-Item -LiteralPath $registerPath -Destination (Join-Path $pluginDir 'register.ps1') -Force
        }
        if ($unregister) {
            $unregisterPath = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $ManifestPath) $unregister))
            if (-not (Test-Path -LiteralPath $unregisterPath -PathType Leaf)) { throw "卸载脚本不存在: $unregisterPath" }
            Copy-Item -LiteralPath $unregisterPath -Destination (Join-Path $pluginDir 'unregister.ps1') -Force
        }
        $result += [ordered]@{ id = $id; directory = "plugins/$id"; register = [bool]$register; unregister = [bool]$unregister }
    }
    return $result
}

Write-Info "========================================"
Write-Info "工作项目助手 - 分发包构建脚本"
Write-Info "========================================"
Write-Info ""
Write-Info "版本: $version"
Write-Info "项目根目录: $rootPath"
Write-Info "分发目录: $distDir"
Write-Info ""

# 清理旧的分发目录
if (Test-Path $distDir) {
    Write-Warning "清理旧的分发目录..."
    Remove-Item $distDir -Recurse -Force
}

# 创建目录结构
New-Item -ItemType Directory -Path $distDir -Force | Out-Null
New-Item -ItemType Directory -Path $tempBuildDir -Force | Out-Null
New-Item -ItemType Directory -Path $packageDir -Force | Out-Null

# 构建项目
function Build-Project {
    param(
        [string]$ProjectPath,
        [string]$Configuration = "Release",
        [string]$OutputDir
    )
    
    Write-Info "正在构建项目: $ProjectPath"
    $csprojPath = Join-Path $ProjectPath "*.csproj"
    $csprojFile = Get-Item $csprojPath -ErrorAction SilentlyContinue
    
    if (-not $csprojFile) {
        Write-Error "未找到 .csproj 文件: $csprojPath"
        return $false
    }
    
    Write-Info "项目文件: $($csprojFile.FullName)"
    
    $buildArgs = @(
        "build",
        $csprojFile.FullName,
        "-c", $Configuration,
        "--no-incremental",
        "-o", $OutputDir
    )
    
    try {
        $result = & dotnet @buildArgs 2>&1
        if ($LASTEXITCODE -eq 0) {
            Write-Success "构建成功: $($csprojFile.Name)"
            return $true
        } else {
            Write-Error "构建失败: $($csprojFile.Name)"
            Write-Error $result
            return $false
        }
    } catch {
        Write-Error "构建出错: $_"
        return $false
    }
}

# 复制文件到分发目录
function Copy-DistributionFiles {
    param(
        [string]$SourceDir,
        [string]$DestDir,
        [string[]]$IncludePatterns = @("*"),
        [string[]]$ExcludePatterns = @()
    )
    
    if (-not (Test-Path $SourceDir)) {
        Write-Warning "源目录不存在: $SourceDir"
        return
    }
    
    Write-Info "复制文件: $SourceDir -> $DestDir"
    
    foreach ($pattern in $IncludePatterns) {
        $files = Get-ChildItem -Path $SourceDir -Filter $pattern -Recurse -File
        
        foreach ($file in $files) {
            $shouldExclude = $false
            foreach ($exclude in $ExcludePatterns) {
                if ($file.Name -like $exclude -or $file.FullName -like "*$exclude*") {
                    $shouldExclude = $true
                    break
                }
            }
            
            if (-not $shouldExclude) {
                $relativePath = $file.FullName.Substring($SourceDir.Length).TrimStart('\')
                $destPath = Join-Path $DestDir $relativePath
                $destDirPath = Split-Path $destPath -Parent
                
                if (-not (Test-Path $destDirPath)) {
                    New-Item -ItemType Directory -Path $destDirPath -Force | Out-Null
                }
                
                Copy-Item $file.FullName -Destination $destPath -Force
                Write-Verbose "复制: $($file.Name)"
            }
        }
    }
}

# 步骤1: 构建所有项目
Write-Info "========================================"
Write-Info "步骤 1/5: 构建项目"
Write-Info "========================================"

$cadOutputDir = Join-Path $tempBuildDir "cad_plugin"
$swOutputDir = Join-Path $tempBuildDir "sw_plugin"
$swLoaderOutputDir = Join-Path $tempBuildDir "sw_plugin_loader"
$tsOutputDir = Join-Path $tempBuildDir "typescript"

$cadBuildSuccess = Build-Project -ProjectPath (Join-Path $rootPath "csharp_cad\cad_plugin") -Configuration "Release" -OutputDir $cadOutputDir
$swBuildSuccess = Build-Project -ProjectPath (Join-Path $rootPath "csharp_sw\sw_plugin") -Configuration "Release" -OutputDir $swOutputDir
$swLoaderBuildSuccess = Build-Project -ProjectPath (Join-Path $rootPath "csharp_sw\sw_plugin_loader") -Configuration "Release" -OutputDir $swLoaderOutputDir
$tsBuildSuccess = $false
if (-not $SkipTypeScript) {
    $tsProjectPath = Join-Path $rootPath "my_typescript"
    Write-Info "正在构建 TypeScript/Electron 项目: $tsProjectPath"
    Write-Info "注入客户端 VITE_* → $ClientServerBaseUrl"
    # Vite：进程环境变量优先于 .env.local，保证分发包打进共用服务器地址
    foreach ($key in $ClientEnvMap.Keys) {
        if ($key.StartsWith("VITE_")) {
            Set-Item -Path "Env:$key" -Value ([string]$ClientEnvMap[$key])
        }
    }
    # 分发构建需要可运行的 Vite 产物；类型检查单独通过 npm run typecheck 执行。
    & npm.cmd run build:bundle --prefix $tsProjectPath
    $tsBuildSuccess = ($LASTEXITCODE -eq 0)
    if ($tsBuildSuccess) {
        New-Item -ItemType Directory -Path $tsOutputDir -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $tsProjectPath "dist") -Destination (Join-Path $tsOutputDir "dist") -Recurse -Force
        if (Test-Path (Join-Path $tsProjectPath "dist-electron")) {
            Copy-Item -LiteralPath (Join-Path $tsProjectPath "dist-electron") -Destination (Join-Path $tsOutputDir "dist-electron") -Recurse -Force
        }
        Copy-Item -LiteralPath (Join-Path $tsProjectPath "package.json") -Destination $tsOutputDir -Force
        Copy-Item -LiteralPath (Join-Path $tsProjectPath "package-lock.json") -Destination $tsOutputDir -Force
        # 主进程按需动态加载此模块；精简分发包也必须保留它。
        $serverOutputDir = Join-Path $tsOutputDir "server"
        New-Item -ItemType Directory -Path $serverOutputDir -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $tsProjectPath "server\ensurePluginBridge.mjs") -Destination $serverOutputDir -Force
        # 分发专用启动脚本：先加载 client.env，再启动 Electron
        $runBatPath = Join-Path $tsOutputDir "run-electron.bat"
        $runBatDist = @'
@echo off
cd /d "%~dp0"
REM Load client.env (shared server) into process environment
if exist "%~dp0client.env" for /f "usebackq eol=# tokens=1,* delims==" %%A in ("%~dp0client.env") do if not "%%A"=="" if not "%%B"=="" set "%%A=%%B"
if exist "%~dp0..\client.env" for /f "usebackq eol=# tokens=1,* delims==" %%A in ("%~dp0..\client.env") do if not "%%A"=="" if not "%%B"=="" set "%%A=%%B"
set "ELECTRON_OVERRIDE_DIST_PATH="
set "ELECTRON_SKIP_BINARY_DOWNLOAD="
set "ELECTRON_MIRROR=https://npmmirror.com/mirrors/electron/"
set "ELECTRON_EXECUTABLE="

REM Prefer a globally installed Electron to avoid downloading another binary.
for /f "delims=" %%E in ('where electron 2^>nul') do if not defined ELECTRON_EXECUTABLE set "ELECTRON_EXECUTABLE=%%E"
if not defined ELECTRON_EXECUTABLE if exist "%~dp0..\..\node_modules\electron\dist\electron.exe" set "ELECTRON_EXECUTABLE=%~dp0..\..\node_modules\electron\dist\electron.exe"
if not defined ELECTRON_EXECUTABLE if exist "%~dp0..\node_modules\electron\dist\electron.exe" set "ELECTRON_EXECUTABLE=%~dp0..\node_modules\electron\dist\electron.exe"
if not defined ELECTRON_EXECUTABLE if exist "node_modules\electron\dist\electron.exe" set "ELECTRON_EXECUTABLE=%~dp0node_modules\electron\dist\electron.exe"

REM The Vite Electron main bundle keeps CJS runtime dependencies external.
REM Prefer the shared dependency cache before falling back to npm ci.
set "LOCAL_NODE_MODULES=%~dp0node_modules"
set "SHARED_NODE_MODULES=%~dp0..\..\node_modules"
if exist "%LOCAL_NODE_MODULES%\exceljs\package.json" goto runtime_deps_ready
if exist "%SHARED_NODE_MODULES%\exceljs\package.json" (
  echo Linking runtime dependencies from %SHARED_NODE_MODULES% ...
  if not exist "%LOCAL_NODE_MODULES%" mkdir "%LOCAL_NODE_MODULES%"
  for %%P in (dotenv exceljs fast-xml-parser jspdf react react-dom react-markdown sql.js) do (
    if exist "%SHARED_NODE_MODULES%\%%P" if not exist "%LOCAL_NODE_MODULES%\%%P" mklink /J "%LOCAL_NODE_MODULES%\%%P" "%SHARED_NODE_MODULES%\%%P" >nul
  )
  goto runtime_deps_ready
)

echo Shared runtime dependencies are unavailable. Installing project dependencies...
where npm >nul 2>nul
if errorlevel 1 (
  echo npm was not found. Install Node.js first.
  pause
  exit /b 1
)
if defined ELECTRON_EXECUTABLE (
  call npm ci --omit=dev --ignore-scripts=false
) else (
  call npm ci --ignore-scripts=false
)
if errorlevel 1 (
  echo npm ci failed.
  pause
  exit /b 1
)
if not defined ELECTRON_EXECUTABLE if exist "node_modules\electron\dist\electron.exe" set "ELECTRON_EXECUTABLE=%~dp0node_modules\electron\dist\electron.exe"

:runtime_deps_ready

if not defined ELECTRON_EXECUTABLE (
  echo Electron is not available globally or locally. Cannot start.
  pause
  exit /b 1
)

REM Replace the desktop shortcut on every launch so it always points here.
set "WORK_ASSISTANT_BAT=%~f0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "$desktop = [Environment]::GetFolderPath('Desktop'); $shortcut = Join-Path $desktop '工作项目助手.lnk'; if (Test-Path -LiteralPath $shortcut) { Remove-Item -LiteralPath $shortcut -Force }; $ws = New-Object -ComObject WScript.Shell; $sc = $ws.CreateShortcut($shortcut); $sc.TargetPath = $env:WORK_ASSISTANT_BAT; $sc.WorkingDirectory = Split-Path -Parent $env:WORK_ASSISTANT_BAT; $sc.Description = '工作项目助手'; $sc.Save()"

echo Using Electron: %ELECTRON_EXECUTABLE%
start "Work Project Assistant" "%ELECTRON_EXECUTABLE%" .
'@
        Set-Content -LiteralPath $runBatPath -Value $runBatDist -Encoding ASCII
        Write-Success "TypeScript/Electron 构建成功"
    } else {
        Write-Error "TypeScript/Electron 构建失败"
    }
}

Write-Info ""

# 步骤2: 复制CAD插件文件
Write-Info "========================================"
Write-Info "步骤 2/5: 复制 CAD 插件文件"
Write-Info "========================================"

if ($cadBuildSuccess) {
    $cadDestDir = Join-Path $packageDir "cad_plugin"
    New-Item -ItemType Directory -Path $cadDestDir -Force | Out-Null
    
    # 复制DLL和依赖
    Copy-DistributionFiles -SourceDir $cadOutputDir -DestDir $cadDestDir -IncludePatterns @("*.dll", "*.json", "*.config") -ExcludePatterns @("*.pdb", "refint", "ref")
    
    # 复制注册脚本
    Copy-Item (Join-Path $rootPath "csharp_cad\cad_plugin\register.ps1") -Destination (Join-Path $cadDestDir "register.ps1") -Force
    Copy-Item (Join-Path $rootPath "csharp_cad\cad_plugin\unregister.ps1") -Destination (Join-Path $cadDestDir "unregister.ps1") -Force
    
    Write-Success "CAD插件文件复制完成"
} else {
    Write-Warning "CAD插件构建失败，跳过文件复制"
}

Write-Info ""

# 步骤3: 复制SolidWorks插件文件
Write-Info "========================================"
Write-Info "步骤 3/5: 复制 SolidWorks 插件文件"
Write-Info "========================================"

if ($swBuildSuccess -and $swLoaderBuildSuccess) {
    $swDestDir = Join-Path $packageDir "sw_plugin"
    $swCoreDestDir = Join-Path $swDestDir "core"
    New-Item -ItemType Directory -Path $swDestDir -Force | Out-Null
    New-Item -ItemType Directory -Path $swCoreDestDir -Force | Out-Null
    
    # 复制SW核心业务插件DLL和依赖到 core 子目录
    $swCoreDir = Join-Path $swOutputDir "core"
    if (Test-Path $swCoreDir) {
        Copy-DistributionFiles -SourceDir $swCoreDir -DestDir $swCoreDestDir -IncludePatterns @("*.dll", "*.json", "*.config", "*.ps1", "*.png", "*.DRWDOT", "*.prtdot", "*.asmdot", "*.slddrt", "*.sldbomtbt") -ExcludePatterns @("*.pdb", "refint", "ref")
    } else {
        # 如果没有 core 子目录，直接从输出目录复制到 core
        Copy-DistributionFiles -SourceDir $swOutputDir -DestDir $swCoreDestDir -IncludePatterns @("*.dll", "*.json", "*.config", "*.ps1", "*.png", "*.DRWDOT", "*.prtdot", "*.asmdot", "*.slddrt", "*.sldbomtbt") -ExcludePatterns @("*.pdb", "refint", "ref")
    }
    
    # 复制SW插件加载器到 sw_plugin 根目录
    Copy-DistributionFiles -SourceDir $swLoaderOutputDir -DestDir $swDestDir -IncludePatterns @("*.dll", "*.ps1") -ExcludePatterns @("*.pdb", "refint", "ref")
    
    # 复制SW注册脚本到 sw_plugin 根目录
    Copy-Item (Join-Path $rootPath "csharp_sw\sw_plugin_loader\register_addin.ps1") -Destination (Join-Path $swDestDir "register_addin.ps1") -Force
    Copy-Item (Join-Path $rootPath "csharp_sw\sw_plugin_loader\unregister_addin.ps1") -Destination (Join-Path $swDestDir "unregister_addin.ps1") -Force
    
    Write-Success "SolidWorks插件文件复制完成"
} else {
    Write-Warning "SolidWorks插件构建失败，跳过文件复制"
}

# 步骤4: 复制外部 DLL 插件
Write-Info "========================================"
Write-Info "步骤 4/7: 复制外部 DLL 插件"
Write-Info "========================================"
$externalPlugins = @()
if ($PluginManifest) {
    $externalPlugins = Copy-ExternalDllPlugins -ManifestPath ([IO.Path]::GetFullPath($PluginManifest)) -DestinationRoot (Join-Path $packageDir "plugins")
    $externalPlugins | ConvertTo-Json -Depth 5 | Out-File (Join-Path $packageDir "plugins\plugins.json") -Encoding UTF8
    Write-Success "外部 DLL 插件复制完成: $($externalPlugins.Count) 个"
} else {
    Write-Info "未提供外部 DLL 插件清单，跳过"
}

# 步骤5: 复制 TypeScript/Electron 产物
Write-Info "========================================"
Write-Info "步骤 5/7: 复制 TypeScript/Electron 产物"
Write-Info "========================================"
if ($tsBuildSuccess) {
    $tsDestDir = Join-Path $packageDir "typescript"
    Copy-Item -LiteralPath $tsOutputDir -Destination $tsDestDir -Recurse -Force
    Write-Success "TypeScript/Electron 文件复制完成"
} elseif (-not $SkipTypeScript) {
    Write-Warning "TypeScript/Electron 构建失败，跳过文件复制"
}

# 写入 client.env（包根目录 + typescript 目录）
$clientEnvText = Get-ClientEnvFileText
$clientEnvPath = Join-Path $packageDir "client.env"
Set-Content -LiteralPath $clientEnvPath -Value $clientEnvText -Encoding UTF8
if (Test-Path (Join-Path $packageDir "typescript")) {
    Set-Content -LiteralPath (Join-Path $packageDir "typescript\client.env") -Value $clientEnvText -Encoding UTF8
}
Write-Success "已生成 client.env → $ClientServerBaseUrl"

Write-Info ""

# 步骤6: 创建安装脚本
Write-Info "========================================"
Write-Info "步骤 6/7: 创建安装脚本"
Write-Info "========================================"

# 生成安装时写入的环境变量块（值在打包时已展开）
$clientEnvPairsPs = ($ClientEnvMap.GetEnumerator() | ForEach-Object {
    "        @{ Name = '$($_.Key)'; Value = '$($_.Value)' }"
}) -join ",`n"

$installScript = @'
# install.ps1 - 工作项目助手安装脚本
# 分发版本安装程序

[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

$ErrorActionPreference = "Stop"

function Write-ColorOutput($ForegroundColor) {
    $fc = $host.UI.RawUI.ForegroundColor
    $host.UI.RawUI.ForegroundColor = $ForegroundColor
    if ($args) {
        Write-Host ($args -join ' ')
    }
    $host.UI.RawUI.ForegroundColor = $fc
}

function Write-Success { Write-ColorOutput Green @args }
function Write-Error { Write-ColorOutput Red @args }
function Write-Warning { Write-ColorOutput Yellow @args }
function Write-Info { Write-ColorOutput Cyan @args }

# 检查管理员权限
function Test-Admin {
    $isAdmin = ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    return $isAdmin
}

# 请求管理员权限
function Request-Admin {
    if (-not (Test-Admin)) {
        Write-Warning "需要管理员权限来注册DLL..."
        Write-Warning "正在请求管理员权限..."
        Start-Process powershell -ArgumentList "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`"" -Verb RunAs
        exit
    }
}

# 注册CAD插件
function Register-CADPlugin {
    $scriptDir = $PSScriptRoot
    $cadDir = Join-Path $scriptDir "cad_plugin"
    $registerScript = Join-Path $cadDir "register.ps1"
    
    if (Test-Path $registerScript) {
        Write-Info "注册 AutoCAD 插件..."
        & powershell -NoProfile -ExecutionPolicy Bypass -File $registerScript
        if ($LASTEXITCODE -eq 0) {
            Write-Success "AutoCAD插件注册成功"
            return $true
        }
    }
    return $false
}

# 注册SW插件
function Register-SWPlugin {
    $scriptDir = $PSScriptRoot
    $swDir = Join-Path $scriptDir "sw_plugin"
    $registerScript = Join-Path $swDir "register_addin.ps1"
    
    if (Test-Path $registerScript) {
        Write-Info "注册 SolidWorks 插件..."
        & powershell -NoProfile -ExecutionPolicy Bypass -File $registerScript
        if ($LASTEXITCODE -eq 0) {
            Write-Success "SolidWorks插件注册成功"
            return $true
        }
    }
    return $false
}

function Register-ExternalPlugins {
    $pluginsDir = Join-Path $PSScriptRoot "plugins"
    if (-not (Test-Path $pluginsDir)) { return }
    foreach ($script in Get-ChildItem $pluginsDir -Filter register.ps1 -Recurse -File) {
        Write-Info "注册外部插件: $($script.Directory.Name)"
        & powershell -NoProfile -ExecutionPolicy Bypass -File $script.FullName
        if ($LASTEXITCODE -ne 0) { Write-Warning "外部插件注册失败: $($script.FullName)" }
    }
}

# @@CLIENT_ENV_SETUP@@

# 创建桌面快捷方式
function Create-DesktopShortcut {
    param(
        [string]$Name,
        [string]$TargetPath,
        [string]$Arguments = "",
        [string]$Description = ""
    )
    
    $WshShell = New-Object -ComObject WScript.Shell
    $desktopPath = [Environment]::GetFolderPath("Desktop")
    $shortcutPath = Join-Path $desktopPath "$Name.lnk"
    
    $shortcut = $WshShell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $TargetPath
    $shortcut.Arguments = $Arguments
    $shortcut.Description = $Description
    $shortcut.Save()
    
    Write-Success "桌面快捷方式已创建: $shortcutPath"
}

# 创建快捷方式
function Create-Shortcuts {
    $scriptDir = $PSScriptRoot
    
    # CAD快捷方式
    $cadDllPath = Join-Path $scriptDir "cad_plugin\cad_plugin.dll"
    if (Test-Path $cadDllPath) {
        $acadExe = Get-ChildItem "C:\Program Files\Autodesk\AutoCAD *\acad.exe" -ErrorAction SilentlyContinue | 
                   Select-Object -First 1 -ExpandProperty FullName
        if ($acadExe) {
            Create-DesktopShortcut -Name "工作项目助手-CAD" -TargetPath $acadExe -Description "工作项目助手 - AutoCAD插件"
        }
    }
    
    # SW快捷方式
    $swDllPath = Join-Path $scriptDir "sw_plugin\sw_plugin_loader.dll"
    if (Test-Path $swDllPath) {
        $swExe = Get-ChildItem "C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe" -ErrorAction SilentlyContinue | 
                  Select-Object -First 1 -ExpandProperty FullName
        if ($swExe) {
            Create-DesktopShortcut -Name "工作项目助手-SW" -TargetPath $swExe -Description "工作项目助手 - SolidWorks插件"
        }
    }
    
    # 项目目录快捷方式
    Create-DesktopShortcut -Name "工作项目助手-安装目录" -TargetPath $scriptDir -Description "工作项目助手 - 安装目录"
}

# 主函数
function Main {
    Write-Info "========================================"
    Write-Info "工作项目助手 - 安装程序"
    Write-Info "========================================"
    Write-Info ""
    
    Request-Admin
    
    $scriptDir = $PSScriptRoot
    Write-Info "安装目录: $scriptDir"
    Write-Info ""

    # 客户端共用服务器环境变量（SolidWorks 插件 / Electron）
    Write-Info "========================================"
    Write-Info "写入客户端环境变量"
    Write-Info "========================================"
    Set-ClientEnvironmentVariables
    Write-Info ""
    
    # 注册插件
    Write-Info "========================================"
    Write-Info "注册插件"
    Write-Info "========================================"
    
    $cadRegSuccess = Register-CADPlugin
    $swRegSuccess = Register-SWPlugin
    Register-ExternalPlugins
    
    Write-Info ""
    
    # 创建快捷方式
    Write-Info "========================================"
    Write-Info "创建桌面快捷方式"
    Write-Info "========================================"
    Create-Shortcuts
    
    Write-Info ""
    
    # 总结
    Write-Info "========================================"
    Write-Info "安装完成"
    Write-Info "========================================"
    Write-Info ""
    
    if ($cadRegSuccess) {
        Write-Success "✓ AutoCAD插件注册成功"
    } else {
        Write-Warning "⚠ AutoCAD插件注册失败或跳过"
    }
    
    if ($swRegSuccess) {
        Write-Success "✓ SolidWorks插件注册成功"
    } else {
        Write-Warning "⚠ SolidWorks插件注册失败或跳过"
    }
    
    Write-Info ""
    Write-Info "桌面快捷方式已创建"
    Write-Info "客户端已指向共用服务器（见 client.env）。请重新打开 SolidWorks 使环境变量生效。"
    Write-Info ""
    
    Read-Host "按Enter键退出"
}

Main
'@

$clientEnvSetupBlock = @"
# 直接写注册表，避免 [Environment]::SetEnvironmentVariable 对每个变量广播
# WM_SETTINGCHANGE；SolidWorks/资源管理器未响应时会长时间卡住。
function Set-PersistentEnvVar {
    param(
        [Parameter(Mandatory = `$true)][string]`$Name,
        [AllowNull()][string]`$Value,
        [Parameter(Mandatory = `$true)][ValidateSet('User', 'Machine')][string]`$Target
    )
    `$hivePath = if (`$Target -eq 'Machine') {
        'HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
    } else {
        'HKEY_CURRENT_USER\Environment'
    }
    `$psPath = if (`$Target -eq 'Machine') {
        'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
    } else {
        'HKCU:\Environment'
    }
    if ([string]::IsNullOrEmpty(`$Value)) {
        if (Get-ItemProperty -LiteralPath `$psPath -Name `$Name -ErrorAction SilentlyContinue) {
            Remove-ItemProperty -LiteralPath `$psPath -Name `$Name -Force -ErrorAction SilentlyContinue
        }
    } else {
        [Microsoft.Win32.Registry]::SetValue(`$hivePath, `$Name, `$Value, [Microsoft.Win32.RegistryValueKind]::String)
    }
}

function Send-EnvironmentChangeBroadcast {
    try {
        if (-not ('Win32.EnvBroadcast' -as [type])) {
            `$cs = '[DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);'
            Add-Type -Namespace Win32 -Name EnvBroadcast -MemberDefinition `$cs
        }
        `$result = [IntPtr]::Zero
        # HWND_BROADCAST + WM_SETTINGCHANGE；短超时 + ABORTIFHUNG，避免安装卡住
        [void][Win32.EnvBroadcast]::SendMessageTimeout(
            [IntPtr]0xffff, [uint32]0x001A, [IntPtr]::Zero, 'Environment',
            [uint32]0x0002, [uint32]500, [ref]`$result)
    } catch {
        # 广播失败不影响安装；新进程仍从注册表读取
    }
}

function Set-ClientEnvironmentVariables {
    `$pairs = @(
$clientEnvPairsPs
    )
    foreach (`$p in `$pairs) {
        Write-Info ("写入环境变量 " + `$p.Name + " ...")
        Set-PersistentEnvVar -Name `$p.Name -Value `$p.Value -Target 'Machine'
        Set-PersistentEnvVar -Name `$p.Name -Value `$p.Value -Target 'User'
        Set-Item -Path ("Env:" + `$p.Name) -Value `$p.Value
        Write-Success ("环境变量 " + `$p.Name + " = " + `$p.Value)
    }
    Write-Info "通知系统环境变量已变更..."
    Send-EnvironmentChangeBroadcast
}
"@

$installScript = $installScript.Replace('# @@CLIENT_ENV_SETUP@@', $clientEnvSetupBlock)

$installScriptPath = Join-Path $packageDir "install.ps1"
$installScript | Out-File -FilePath $installScriptPath -Encoding UTF8

Write-Success "安装脚本创建完成: install.ps1（含客户端环境变量）"

# 创建卸载脚本
$uninstallScript = @'
# uninstall.ps1 - 工作项目助手卸载脚本

[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

function Write-ColorOutput($ForegroundColor) {
    $fc = $host.UI.RawUI.ForegroundColor
    $host.UI.RawUI.ForegroundColor = $ForegroundColor
    if ($args) {
        Write-Host ($args -join ' ')
    }
    $host.UI.RawUI.ForegroundColor = $fc
}

function Write-Success { Write-ColorOutput Green @args }
function Write-Error { Write-ColorOutput Red @args }
function Write-Warning { Write-ColorOutput Yellow @args }
function Write-Info { Write-ColorOutput Cyan @args }

function Test-Admin {
    $isAdmin = ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    return $isAdmin
}

function Request-Admin {
    if (-not (Test-Admin)) {
        Write-Warning "需要管理员权限来卸载插件..."
        Start-Process powershell -ArgumentList "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`"" -Verb RunAs
        exit
    }
}

function Unregister-CADPlugin {
    $scriptDir = $PSScriptRoot
    $cadDir = Join-Path $scriptDir "cad_plugin"
    $unregisterScript = Join-Path $cadDir "unregister.ps1"
    
    if (Test-Path $unregisterScript) {
        Write-Info "卸载 AutoCAD 插件..."
        & powershell -NoProfile -ExecutionPolicy Bypass -File $unregisterScript
        return $true
    }
    return $false
}

function Unregister-SWPlugin {
    $scriptDir = $PSScriptRoot
    $swDir = Join-Path $scriptDir "sw_plugin"
    $unregisterScript = Join-Path $swDir "unregister_addin.ps1"
    
    if (Test-Path $unregisterScript) {
        Write-Info "卸载 SolidWorks 插件..."
        & powershell -NoProfile -ExecutionPolicy Bypass -File $unregisterScript
        return $true
    }
    return $false
}

function Unregister-ExternalPlugins {
    $pluginsDir = Join-Path $PSScriptRoot "plugins"
    if (-not (Test-Path $pluginsDir)) { return }
    $scripts = @(Get-ChildItem $pluginsDir -Filter unregister.ps1 -Recurse -File)
    [array]::Reverse($scripts)
    foreach ($script in $scripts) {
        Write-Info "卸载外部插件: $($script.Directory.Name)"
        & powershell -NoProfile -ExecutionPolicy Bypass -File $script.FullName
        if ($LASTEXITCODE -ne 0) { Write-Warning "外部插件卸载失败: $($script.FullName)" }
    }
}

# @@CLIENT_ENV_REMOVE@@

function Remove-PluginData {
    Write-Info "清理插件数据缓存..."

    $appDataRoots = @(
        [Environment]::GetFolderPath("ApplicationData"),
        [Environment]::GetFolderPath("LocalApplicationData")
    )
    foreach ($root in $appDataRoots) {
        $dataDir = Join-Path $root "SolidWorksAddinStudy"
        if (Test-Path $dataDir) {
            Remove-Item $dataDir -Recurse -Force -ErrorAction SilentlyContinue
            Write-Success "已清理: $dataDir"
        }
    }

    # 只清理插件维护的索引库，不删除 E:\my_data 下的用户工程数据。
    $dataFiles = @(
        "E:\my_data\part_assembly_membership.db",
        "E:\my_data\part_assembly_membership.db-wal",
        "E:\my_data\part_assembly_membership.db-shm"
    )
    foreach ($dataFile in $dataFiles) {
        if (Test-Path $dataFile) {
            Remove-Item $dataFile -Force -ErrorAction SilentlyContinue
            Write-Success "已清理: $dataFile"
        }
    }
}

function Remove-Shortcuts {
    $desktopPath = [Environment]::GetFolderPath("Desktop")
    
    $shortcuts = @("工作项目助手-CAD.lnk", "工作项目助手-SW.lnk", "工作项目助手-安装目录.lnk")
    
    foreach ($shortcut in $shortcuts) {
        $shortcutPath = Join-Path $desktopPath $shortcut
        if (Test-Path $shortcutPath) {
            Remove-Item $shortcutPath -Force
            Write-Success "删除快捷方式: $shortcut"
        }
    }
}

function Main {
    Write-Info "========================================"
    Write-Info "工作项目助手 - 卸载程序"
    Write-Info "========================================"
    Write-Info ""
    
    Request-Admin
    
    Write-Warning "即将卸载工作项目助手插件..."
    $confirm = Read-Host "确认卸载? (Y/N)"
    
    if ($confirm -ne "Y" -and $confirm -ne "y") {
        Write-Info "取消卸载"
        return
    }
    
    Write-Info ""
    
    Remove-PluginData
    Unregister-CADPlugin
    Unregister-SWPlugin
    Unregister-ExternalPlugins
    Remove-ClientEnvironmentVariables
    Remove-Shortcuts
    
    Write-Info ""
    Write-Success "卸载完成"
    Write-Info "可以手动删除安装目录"
    
    Read-Host "按Enter键退出"
}

Main
'@

$clientEnvNamesPs = ($ClientEnvMap.Keys | ForEach-Object { "        '$_'" }) -join ",`n"
$clientEnvRemoveBlock = @"
function Set-PersistentEnvVar {
    param(
        [Parameter(Mandatory = `$true)][string]`$Name,
        [AllowNull()][string]`$Value,
        [Parameter(Mandatory = `$true)][ValidateSet('User', 'Machine')][string]`$Target
    )
    `$hivePath = if (`$Target -eq 'Machine') {
        'HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
    } else {
        'HKEY_CURRENT_USER\Environment'
    }
    `$psPath = if (`$Target -eq 'Machine') {
        'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
    } else {
        'HKCU:\Environment'
    }
    if ([string]::IsNullOrEmpty(`$Value)) {
        if (Get-ItemProperty -LiteralPath `$psPath -Name `$Name -ErrorAction SilentlyContinue) {
            Remove-ItemProperty -LiteralPath `$psPath -Name `$Name -Force -ErrorAction SilentlyContinue
        }
    } else {
        [Microsoft.Win32.Registry]::SetValue(`$hivePath, `$Name, `$Value, [Microsoft.Win32.RegistryValueKind]::String)
    }
}

function Send-EnvironmentChangeBroadcast {
    try {
        if (-not ('Win32.EnvBroadcast' -as [type])) {
            `$cs = '[DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);'
            Add-Type -Namespace Win32 -Name EnvBroadcast -MemberDefinition `$cs
        }
        `$result = [IntPtr]::Zero
        [void][Win32.EnvBroadcast]::SendMessageTimeout(
            [IntPtr]0xffff, [uint32]0x001A, [IntPtr]::Zero, 'Environment',
            [uint32]0x0002, [uint32]500, [ref]`$result)
    } catch { }
}

function Remove-ClientEnvironmentVariables {
    `$names = @(
$clientEnvNamesPs
    )
    foreach (`$name in `$names) {
        Write-Info ("删除环境变量 " + `$name + " ...")
        Set-PersistentEnvVar -Name `$name -Value `$null -Target 'Machine'
        Set-PersistentEnvVar -Name `$name -Value `$null -Target 'User'
        Remove-Item -Path ("Env:" + `$name) -ErrorAction SilentlyContinue
        Write-Success ("已删除环境变量 " + `$name)
    }
    Write-Info "通知系统环境变量已变更..."
    Send-EnvironmentChangeBroadcast
}
"@
$uninstallScript = $uninstallScript.Replace('# @@CLIENT_ENV_REMOVE@@', $clientEnvRemoveBlock)

$uninstallScriptPath = Join-Path $packageDir "uninstall.ps1"
$uninstallScript | Out-File -FilePath $uninstallScriptPath -Encoding UTF8

Write-Success "卸载脚本创建完成: uninstall.ps1（含清除客户端环境变量）"

# 创建README
$readmeContent = @'
# 工作项目助手 - 安装包

## 安装说明

1. **解压文件**
   - 将压缩包解压到任意目录

2. **运行安装脚本**
   - 右键点击 `install.ps1`
   - 选择"使用PowerShell运行"
   - 或在PowerShell中运行：`.\install.ps1`

3. **完成安装**
   - 脚本会自动注册插件
   - 写入客户端共用服务器环境变量（见 `client.env`）
   - 在桌面创建快捷方式
   - **请重新打开 SolidWorks**，环境变量才会被插件进程读取

## 客户端共用服务器

本包已配置为连接共用服务器（内网穿透/局域网）。安装后会写入例如：

- `SW_DB_PROXY_FORWARD_URL` → 向量库 / 数据库代理（类别/喷漆标注读写）
- `SW_USE_REMOTE_VECTOR_DB=1` → SolidWorks 插件标注写入服务器库，不写客户端本机
- `VITE_CHAT_API_URL` 等 → 前端「向量标注库」页经 `/api/vector-labels` 查看/删除服务器标注

包内 `client.env` 可查看具体地址。SolidWorks 桥（8789）仍使用本机，不经穿透。
服务器需保持 chat-proxy 运行，且本机 `E:\my_data\*_vector.db` 为权威库。

## 系统要求

- Windows 7/8/10/11
- .NET Framework 4.8 或更高版本
- 管理员权限（用于注册插件与写环境变量）
- AutoCAD（可选，用于CAD插件）
- SolidWorks（可选，用于SW插件）
- 能访问共用服务器地址（见 client.env）

## 卸载

运行 `uninstall.ps1` 即可卸载插件并清除本包写入的环境变量。

## TypeScript/Electron 前端

`typescript/` 包含已编译的前端和 Electron 主进程。首次运行：

```powershell
cd typescript
.\run-electron.bat
```

（会自动加载 `client.env`）

## 外部 DLL 插件

`plugins/` 中的 DLL 插件由构建时的插件清单复制。若插件带有 `register.ps1` 或
`unregister.ps1`，安装/卸载时会自动调用。未知 DLL 不会被自动注册，注册逻辑由插件提供者负责。

## 功能说明

- **AutoCAD插件**：提供CAD自动化功能
- **SolidWorks插件**：提供SW自动化功能
- **桌面快捷方式**：快速启动CAD/SW并加载插件

## 技术支持

如有问题，请联系技术支持。
'@

$readmePath = Join-Path $packageDir "README.txt"
$readmeContent | Out-File -FilePath $readmePath -Encoding UTF8

Write-Success "README文件创建完成: README.txt"

Write-Info ""

# 步骤5: 打包成ZIP
Write-Info "========================================"
Write-Info "步骤 5/5: 打包分发文件"
Write-Info "========================================"

$zipPath = Join-Path $distDir "$packageName.zip"

Write-Info "正在创建压缩包: $zipPath"

# 如果ZIP文件已存在，先删除它
if (Test-Path $zipPath) {
    Remove-Item $zipPath -Force
}

try {
    # 创建空的ZIP文件
    Set-Content $zipPath ("PK" + [char]5 + [char]6 + ("$([char]0)" * 18))
    
    # 等待文件创建
    Start-Sleep -Milliseconds 500
    
    # 使用PowerShell的ComObject创建ZIP
    $shell = New-Object -ComObject Shell.Application
    $zipFolder = $shell.NameSpace($zipPath)
    
    # 复制文件到ZIP
    $items = Get-ChildItem $packageDir -Recurse
    $totalItems = $items.Count
    $currentItem = 0
    
    foreach ($item in $items) {
        $currentItem++
        $percent = [math]::Round(($currentItem / $totalItems) * 100)
        Write-Progress -Activity "打包文件" -Status "$($item.Name)" -PercentComplete $percent
        
        if ($item.PSIsContainer) {
            $zipFolder.NewFolder($item.Name)
        } else {
            $zipFolder.CopyHere($item.FullName, 0x400) # 0x400 = 不显示进度对话框
            Start-Sleep -Milliseconds 100
        }
    }
    
    Write-Progress -Activity "打包文件" -Completed
    
    Write-Success "压缩包创建完成: $zipPath"
} catch {
    Write-Error "使用ComObject打包失败，尝试使用.NET压缩..."
    
    try {
        # 确保旧的ZIP文件不存在
        if (Test-Path $zipPath) {
            Remove-Item $zipPath -Force
        }
        
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::CreateFromDirectory($packageDir, $zipPath)
        Write-Success "压缩包创建完成: $zipPath"
    } catch {
        Write-Error "压缩失败: $_"
        Write-Warning "请手动压缩 $packageDir 目录"
    }
}

Write-Info ""

# 清理临时目录
Write-Info "清理临时目录..."
Remove-Item $tempBuildDir -Recurse -Force

# 总结
Write-Info "========================================"
Write-Info "分发包构建完成"
Write-Info "========================================"
Write-Info ""
Write-Success "分发包位置: $zipPath"
Write-Success "包大小: $((Get-Item $zipPath).Length / 1MB) MB"
Write-Info ""
Write-Info "分发内容:"
Write-Info "  - CAD插件文件"
Write-Info "  - SolidWorks插件文件"
Write-Info "  - TypeScript/Electron 前端（已注入客户端服务器地址）"
Write-Info "  - client.env / 安装时写入 Windows 环境变量"
Write-Info "  - 安装脚本 (install.ps1)"
Write-Info "  - 卸载脚本 (uninstall.ps1)"
Write-Info "  - 说明文档 (README.txt)"
Write-Info ""
Write-Info "客户端服务器: $ClientServerBaseUrl"
Write-Info "用户解压后运行 install.ps1 即可；改服务器地址请编辑 distribution.client.env 后重新打包"
Write-Info ""

if (-not $NoWait) {
    Read-Host "按Enter键退出"
}
