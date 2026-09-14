# install_and_register.ps1 - 一键构建、注册DLL并创建桌面快捷方式
# 工作项目助手安装脚本

[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

# 补齐本机未加入 PATH 的 dotnet / node 路径（部分 IDE/CI 环境 PATH 被裁剪）
$env:PATH = "C:\Program Files\dotnet;C:\Program Files\nodejs;" + $env:PATH

$ErrorActionPreference = "Stop"

# 颜色输出函数
# 用 Write-Host 输出（不进函数返回值流），否则 $x = Register-Xxx 会把提示文本一并捕获，
# 导致布尔判断恒为真、安装总结误报"注册成功"
function Write-ColorOutput($ForegroundColor) {
    $fc = $host.UI.RawUI.ForegroundColor
    $host.UI.RawUI.ForegroundColor = $ForegroundColor
    if ($args) {
        Write-Host @args
    }
    $host.UI.RawUI.ForegroundColor = $fc
}

function Write-Success { Write-ColorOutput Green @args }
function Write-Error { Write-ColorOutput Red @args }
function Write-Warning { Write-ColorOutput Yellow @args }
function Write-Info { Write-ColorOutput Cyan @args }

# 将目录加入当前进程 PATH，并持久化到用户环境变量 PATH（去重）
function Add-DirectoryToPath {
    param([string]$Dir)
    if (-not (Test-Path $Dir)) {
        Write-Warning "目录不存在，无法加入 PATH: $Dir"
        return
    }
    $pathSep = ';'
    # 当前进程 PATH
    if ($env:PATH -notlike "*$Dir*") {
        $env:PATH = "$Dir$pathSep$env:PATH"
        Write-Info "已加入当前进程 PATH: $Dir"
    }
    # 用户环境变量 PATH
    $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
    if ($userPath -notlike "*$Dir*") {
        $newUserPath = "$Dir$pathSep$userPath"
        [Environment]::SetEnvironmentVariable('Path', $newUserPath, 'User')
        Write-Info "已加入用户环境变量 PATH: $Dir"
    }
}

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

# 构建项目
function Build-Project {
    param(
        [string]$ProjectPath,
        [string]$Configuration = "Release"
    )
    
    Write-Info "正在构建项目: $ProjectPath"
    $csprojPath = Join-Path $ProjectPath "*.csproj"
    $csprojFile = Get-Item $csprojPath -ErrorAction SilentlyContinue
    
    if (-not $csprojFile) {
        Write-Error "未找到 .csproj 文件: $csprojPath"
        return $false
    }
    
    Write-Info "项目文件: $($csprojFile.FullName)"
    Write-Info "配置: $Configuration"
    
    $buildArgs = @(
        "build",
        $csprojFile.FullName,
        "-c", $Configuration,
        "--no-incremental"
    )
    
    try {
        $result = & dotnet @buildArgs
        if ($LASTEXITCODE -eq 0) {
            Write-Success "构建成功: $($csprojFile.Name)"
            return $true
        } else {
            Write-Error "构建失败: $($csprojFile.Name)"
            return $false
        }
    } catch {
        Write-Error "构建出错: $_"
        return $false
    }
}

# 注册CAD插件
function Register-CADPlugin {
    param([string]$ProjectPath)
    
    Write-Info "========================================"
    Write-Info "注册 AutoCAD 插件"
    Write-Info "========================================"
    
    # AutoCAD 加载的是热重载壳 cad_loader.dll（业务核心由壳按 core\ 槽目录加载，
    # 见 csharp_cad\cad_plugin\register.ps1），Release 输出与核心同目录
    $dllPath = Join-Path $ProjectPath "bin\Release\net48\cad_loader.dll"
    
    if (-not (Test-Path $dllPath)) {
        Write-Error "CAD插件加载器DLL不存在: $dllPath"
        return $false
    }
    
    Write-Info "DLL路径: $dllPath"
    
    try {
        $baseKey = 'HKLM:\SOFTWARE\Autodesk\AutoCAD'
        $versions = @()
        
        if (Test-Path $baseKey) {
            Get-ChildItem $baseKey | ForEach-Object {
                $versionName = $_.PSChildName
                $versionPath = $_.PSPath
                
                Get-ChildItem $versionPath | ForEach-Object {
                    if ($_.PSChildName -like 'ACAD-*') {
                        $product = $_.PSChildName
                        $fullPath = Join-Path $versionPath $product
                        $versions += @{Version=$versionName; Product=$product; Path=$fullPath}
                        Write-Info "发现版本: $versionName - $product"
                    }
                }
            }
        }
        
        if ($versions.Count -eq 0) {
            Write-Warning "未找到AutoCAD安装，跳过CAD插件注册"
            return $false
        }
        
        Write-Info "找到 $($versions.Count) 个AutoCAD版本"
        
        foreach ($v in $versions) {
            $appPath = Join-Path $v.Path 'Applications\mycad'
            Write-Info "注册: $($v.Version) - $($v.Product)"
            
            New-Item -Path $appPath -Force | Out-Null
            New-ItemProperty -Path $appPath -Name 'DESCRIPTION' -Value 'CAD Plugin Loader (hot-reload host)' -PropertyType String -Force | Out-Null
            New-ItemProperty -Path $appPath -Name 'LOADCTRLS' -Value 2 -PropertyType DWord -Force | Out-Null
            New-ItemProperty -Path $appPath -Name 'LOADER' -Value $dllPath -PropertyType String -Force | Out-Null
            New-ItemProperty -Path $appPath -Name 'MANAGED' -Value 1 -PropertyType DWord -Force | Out-Null
            
            Write-Success "注册成功: $($v.Version)"
        }
        
        return $true
    } catch {
        Write-Error "注册CAD插件出错: $_"
        return $false
    }
}

# 注册SolidWorks插件
function Register-SWPlugin {
    param([string]$ProjectPath)
    
    Write-Info "========================================"
    Write-Info "注册 SolidWorks 插件"
    Write-Info "========================================"
    
    $dllPath = Join-Path $ProjectPath "bin\Release\net48\sw_plugin_loader.dll"
    
    if (-not (Test-Path $dllPath)) {
        Write-Error "SolidWorks加载器DLL不存在: $dllPath"
        return $false
    }
    
    Write-Info "DLL路径: $dllPath"
    
    $regasm64 = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe'
    $regasm = if (Test-Path $regasm64) { $regasm64 } else { Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\RegAsm.exe' }
    
    try {
        & $regasm $dllPath /codebase
        if ($LASTEXITCODE -eq 0) {
            Write-Success "SolidWorks插件注册成功"
            return $true
        } else {
            Write-Error "SolidWorks插件注册失败 (RegAsm exit $LASTEXITCODE)"
            return $false
        }
    } catch {
        Write-Error "注册SolidWorks插件出错: $_"
        return $false
    }
}

# 构建 TypeScript/Electron 项目
function Build-TypeScript {
    param([string]$TsPath)
    
    Write-Info "========================================"
    Write-Info "构建 TypeScript/Electron 项目"
    Write-Info "========================================"
    
    $packageJson = Join-Path $TsPath "package.json"
    if (-not (Test-Path $packageJson)) {
        Write-Warning "未找到 package.json: $TsPath"
        return $false
    }
    
    Write-Info "项目路径: $TsPath"
    
    # 在 TypeScript 项目目录下执行 npm 命令
    Push-Location $TsPath
    try {
        # 仅在 node_modules 缺失时安装依赖
        if (-not (Test-Path "node_modules")) {
            Write-Info "安装 npm 依赖..."
            & npm.cmd install
            if ($LASTEXITCODE -ne 0) {
                Write-Warning "npm install 失败，尝试继续构建"
            }
        } else {
            Write-Info "node_modules 已存在，跳过 npm install"
        }
        
        Write-Info "构建 TypeScript 产物..."
        & npm.cmd run build:bundle
        if ($LASTEXITCODE -eq 0) {
            Write-Success "TypeScript/Electron 构建成功"
            return $true
        } else {
            Write-Warning "TypeScript/Electron 构建失败"
            return $false
        }
    } finally {
        Pop-Location
    }
}

# 创建桌面快捷方式（指向 my_typescript\t.ps1 一体化启动脚本）
function New-DesktopShortcut {
    param([string]$TsPath)

    Write-Info "========================================"
    Write-Info "创建桌面快捷方式"
    Write-Info "========================================"

    $launcher = Join-Path $TsPath "t.ps1"
    if (-not (Test-Path $launcher)) {
        Write-Warning "未找到启动脚本，跳过桌面快捷方式: $launcher"
        return $false
    }

    try {
        $desktop = [Environment]::GetFolderPath('Desktop')
        if (-not $desktop) {
            Write-Warning "无法解析桌面目录，跳过桌面快捷方式"
            return $false
        }
        $lnkPath = Join-Path $desktop "工作项目助手.lnk"
        $shell = New-Object -ComObject WScript.Shell
        $sc = $shell.CreateShortcut($lnkPath)
        $sc.TargetPath = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
        $sc.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$launcher`""
        $sc.WorkingDirectory = $TsPath
        $sc.Description = "工作项目助手（一体化启动：接口 / 桌面窗 / 隧道）"
        # 图标：优先用 node_modules 里的 electron.exe，缺失则保持默认图标
        $electronExe = Join-Path $TsPath "node_modules\electron\dist\electron.exe"
        if (Test-Path $electronExe) {
            $sc.IconLocation = "$electronExe,0"
        }
        $sc.Save()
        Write-Success "桌面快捷方式已创建: $lnkPath"
        return $true
    } catch {
        Write-Warning "创建桌面快捷方式失败: $_"
        return $false
    }
}

# 主函数
function Main {
    Write-Info "========================================"
    Write-Info "工作项目助手 - 一键安装脚本"
    Write-Info "========================================"
    Write-Info ""
    
    # 请求管理员权限
    Request-Admin
    
    $scriptDir = $PSScriptRoot
    $rootPath = $scriptDir
    
    Write-Info "项目根目录: $rootPath"
    Write-Info ""
    
    # 将 my_typescript 加入 PATH
    $tsPath = Join-Path $rootPath "my_typescript"
    Add-DirectoryToPath -Dir $tsPath
    
    # 构建CAD插件
    Write-Info "========================================"
    Write-Info "步骤 1/6: 构建 AutoCAD 插件"
    Write-Info "========================================"
    $cadProjectPath = Join-Path $rootPath "csharp_cad\cad_plugin"
    $cadBuildSuccess = Build-Project -ProjectPath $cadProjectPath -Configuration "Release"
    
    if ($cadBuildSuccess) {
        # cad_loader（AutoCAD 实际加载的热重载壳）输出到 cad_plugin\bin\Release\net48\
        $cadLoaderProjectPath = Join-Path $rootPath "csharp_cad\cad_loader"
        $cadBuildSuccess = Build-Project -ProjectPath $cadLoaderProjectPath -Configuration "Release"
    }
    
    if ($cadBuildSuccess) {
        Write-Success "AutoCAD插件构建成功"
    } else {
        Write-Warning "AutoCAD插件构建失败或跳过"
    }
    Write-Info ""
    
    # 构建SolidWorks插件
    Write-Info "========================================"
    Write-Info "步骤 2/6: 构建 SolidWorks 插件"
    Write-Info "========================================"
    $swProjectPath = Join-Path $rootPath "csharp_sw\sw_plugin"
    $swBuildSuccess = Build-Project -ProjectPath $swProjectPath -Configuration "Release"
    
    if ($swBuildSuccess) {
        Write-Success "SolidWorks插件构建成功"
    } else {
        Write-Warning "SolidWorks插件构建失败或跳过"
    }
    Write-Info ""
    
    # 构建SolidWorks插件加载器
    Write-Info "========================================"
    Write-Info "步骤 3/6: 构建 SolidWorks 插件加载器"
    Write-Info "========================================"
    $swLoaderProjectPath = Join-Path $rootPath "csharp_sw\sw_plugin_loader"
    $swLoaderBuildSuccess = Build-Project -ProjectPath $swLoaderProjectPath -Configuration "Release"
    
    if ($swLoaderBuildSuccess) {
        Write-Success "SolidWorks插件加载器构建成功"
    } else {
        Write-Warning "SolidWorks插件加载器构建失败或跳过"
    }
    Write-Info ""
    
    # 构建 TypeScript/Electron 项目
    Write-Info "========================================"
    Write-Info "步骤 4/6: 构建 TypeScript/Electron 项目"
    Write-Info "========================================"
    $tsProjectPath = Join-Path $rootPath "my_typescript"
    $tsBuildSuccess = Build-TypeScript -TsPath $tsProjectPath
    if ($tsBuildSuccess) {
        Write-Success "TypeScript/Electron 构建成功"
    } else {
        Write-Warning "TypeScript/Electron 构建失败或跳过"
    }
    Write-Info ""
    
    # 注册插件
    Write-Info "========================================"
    Write-Info "步骤 5/6: 注册插件"
    Write-Info "========================================"
    
    $cadRegSuccess = $false
    if ($cadBuildSuccess) {
        $cadRegSuccess = Register-CADPlugin -ProjectPath $cadProjectPath
    }

    $swRegSuccess = $false
    if ($swLoaderBuildSuccess) {
        $swRegSuccess = Register-SWPlugin -ProjectPath $swProjectPath
    }
    Write-Info ""

    # 桌面快捷方式（工作助手 t.ps1）
    Write-Info "========================================"
    Write-Info "步骤 6/6: 创建桌面快捷方式"
    Write-Info "========================================"
    $desktopShortcutSuccess = New-DesktopShortcut -TsPath $tsProjectPath
    Write-Info ""

    # 总结
    Write-Info "========================================"
    Write-Info "安装完成总结"
    Write-Info "========================================"
    Write-Info ""
    
    if ($cadBuildSuccess -and $cadRegSuccess) {
        Write-Success "✓ AutoCAD插件: 构建成功，注册成功"
    } elseif ($cadBuildSuccess) {
        Write-Warning "⚠ AutoCAD插件: 构建成功，注册失败"
    } else {
        Write-Error "✗ AutoCAD插件: 构建失败"
    }
    
    if ($swBuildSuccess -and $swLoaderBuildSuccess -and $swRegSuccess) {
        Write-Success "✓ SolidWorks插件: 构建成功，注册成功"
    } elseif ($swBuildSuccess -and $swLoaderBuildSuccess) {
        Write-Warning "⚠ SolidWorks插件: 构建成功，注册失败"
    } else {
        Write-Error "✗ SolidWorks插件: 构建失败"
    }
    
    if ($tsBuildSuccess) {
        Write-Success "✓ TypeScript/Electron: 构建成功"
    } else {
        Write-Warning "⚠ TypeScript/Electron: 构建失败或跳过"
    }

    if ($desktopShortcutSuccess) {
        Write-Success "✓ 桌面快捷方式: 已创建（工作项目助手 → t.ps1）"
    } else {
        Write-Warning "⚠ 桌面快捷方式: 未创建"
    }
    
    Write-Info ""
    Write-Info "安装完成，插件已注册，启动 AutoCAD 或 SolidWorks 即可加载使用"
    Write-Info ""
    
}

# 执行主函数
Main
