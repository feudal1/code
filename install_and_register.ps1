# install_and_register.ps1 - 一键构建、注册DLL并创建桌面快捷方�?# 工作项目助手安装脚本

[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

$ErrorActionPreference = "Stop"

# 颜色输出函数
function Write-ColorOutput($ForegroundColor) {
    $fc = $host.UI.RawUI.ForegroundColor
    $host.UI.RawUI.ForegroundColor = $ForegroundColor
    if ($args) {
        Write-Output $args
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

# 请求管理员权�?function Request-Admin {
    if (-not (Test-Admin)) {
        Write-Warning "需要管理员权限来注册DLL..."
        Write-Warning "正在请求管理员权�?.."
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
        Write-Error "未找�?.csproj 文件: $csprojPath"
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
    
    $dllPath = Join-Path $ProjectPath "bin\Release\net48\cad_plugin.dll"
    
    if (-not (Test-Path $dllPath)) {
        Write-Error "CAD插件DLL不存�? $dllPath"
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
            New-ItemProperty -Path $appPath -Name 'DESCRIPTION' -Value 'CAD Plugin' -PropertyType String -Force | Out-Null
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
    
    # 使用 sw_plugin_loader 进行注册
    $loaderPath = Join-Path (Split-Path $ProjectPath -Parent) "sw_plugin_loader"
    $registerScript = Join-Path $loaderPath "register_addin.ps1"
    
    if (-not (Test-Path $registerScript)) {
        Write-Error "注册脚本不存�? $registerScript"
        return $false
    }
    
    Write-Info "注册脚本: $registerScript"
    
    try {
        & powershell -NoProfile -ExecutionPolicy Bypass -File $registerScript
        if ($LASTEXITCODE -eq 0) {
            Write-Success "SolidWorks插件注册成功"
            return $true
        } else {
            Write-Error "SolidWorks插件注册失败"
            return $false
        }
    } catch {
        Write-Error "注册SolidWorks插件出错: $_"
        return $false
    }
}

# 创建桌面快捷方式
function Create-DesktopShortcut {
    param(
        [string]$Name,
        [string]$TargetPath,
        [string]$Arguments = "",
        [string]$Description = "",
        [string]$IconPath = ""
    )
    
    $WshShell = New-Object -ComObject WScript.Shell
    $desktopPath = [Environment]::GetFolderPath("Desktop")
    $shortcutPath = Join-Path $desktopPath "$Name.lnk"
    
    $shortcut = $WshShell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $TargetPath
    $shortcut.Arguments = $Arguments
    $shortcut.Description = $Description
    
    if ($IconPath -and (Test-Path $IconPath)) {
        $shortcut.IconLocation = $IconPath
    }
    
    $shortcut.Save()
    
    Write-Success "桌面快捷方式已创�? $shortcutPath"
}

# 创建工作项目助手快捷方式
function Create-WorkAssistantShortcuts {
    param([string]$RootPath)
    
    Write-Info "========================================"
    Write-Info "创建桌面快捷方式"
    Write-Info "========================================"
    
    # CAD插件快捷方式 - 指向AutoCAD
    $cadDllPath = Join-Path $RootPath "csharp_cad\cad_plugin\bin\Release\net48\cad_plugin.dll"
    if (Test-Path $cadDllPath) {
        # 尝试找到AutoCAD可执行文�?        $acadExe = Get-ChildItem "C:\Program Files\Autodesk\AutoCAD *\acad.exe" -ErrorAction SilentlyContinue | 
                   Select-Object -First 1 -ExpandProperty FullName
        
        if ($acadExe) {
            Create-DesktopShortcut -Name "工作项目助手-CAD" -TargetPath $acadExe -Description "工作项目助手 - AutoCAD插件"
        } else {
            Write-Warning "未找到AutoCAD可执行文件，跳过CAD快捷方式创建"
        }
    }
    
    # SolidWorks插件快捷方式 - 指向SolidWorks
    $swDllPath = Join-Path $RootPath "csharp_sw\sw_plugin\bin\Release\net48\core\sw_plugin.dll"
    if (Test-Path $swDllPath) {
        # 尝试找到SolidWorks可执行文�?        $swExe = Get-ChildItem "C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe" -ErrorAction SilentlyContinue | 
                  Select-Object -First 1 -ExpandProperty FullName
        
        if ($swExe) {
            Create-DesktopShortcut -Name "工作项目助手-SW" -TargetPath $swExe -Description "工作项目助手 - SolidWorks插件"
        } else {
            Write-Warning "未找到SolidWorks可执行文件，跳过SW快捷方式创建"
        }
    }
    
    # 项目文件夹快捷方�?    Create-DesktopShortcut -Name "工作项目助手-项目目录" -TargetPath $RootPath -Description "工作项目助手 - 源代码目�?
}

# 主函�?function Main {
    Write-Info "========================================"
    Write-Info "工作项目助手 - 一键安装脚�?
    Write-Info "========================================"
    Write-Info ""
    
    # 请求管理员权�?    Request-Admin
    
    $scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
    $rootPath = Split-Path -Parent $scriptDir
    
    Write-Info "项目根目�? $rootPath"
    Write-Info ""
    
    # 构建CAD插件
    Write-Info "========================================"
    Write-Info "步骤 1/4: 构建 AutoCAD 插件"
    Write-Info "========================================"
    $cadProjectPath = Join-Path $rootPath "csharp_cad\cad_plugin"
    $cadBuildSuccess = Build-Project -ProjectPath $cadProjectPath -Configuration "Release"
    
    if ($cadBuildSuccess) {
        Write-Success "AutoCAD插件构建成功"
    } else {
        Write-Warning "AutoCAD插件构建失败或跳�?
    }
    Write-Info ""
    
    # 构建SolidWorks插件
    Write-Info "========================================"
    Write-Info "步骤 2/4: 构建 SolidWorks 插件"
    Write-Info "========================================"
    $swProjectPath = Join-Path $rootPath "csharp_sw\sw_plugin"
    $swBuildSuccess = Build-Project -ProjectPath $swProjectPath -Configuration "Release"
    
    if ($swBuildSuccess) {
        Write-Success "SolidWorks插件构建成功"
    } else {
        Write-Warning "SolidWorks插件构建失败或跳�?
    }
    Write-Info ""
    
    # 构建SolidWorks插件加载�?    Write-Info "========================================"
    Write-Info "步骤 3/4: 构建 SolidWorks 插件加载�?
    Write-Info "========================================"
    $swLoaderProjectPath = Join-Path $rootPath "csharp_sw\sw_plugin_loader"
    $swLoaderBuildSuccess = Build-Project -ProjectPath $swLoaderProjectPath -Configuration "Release"
    
    if ($swLoaderBuildSuccess) {
        Write-Success "SolidWorks插件加载器构建成�?
    } else {
        Write-Warning "SolidWorks插件加载器构建失败或跳过"
    }
    Write-Info ""
    
    # 注册插件
    Write-Info "========================================"
    Write-Info "步骤 4/4: 注册插件"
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
    
    # 创建桌面快捷方式
    Create-WorkAssistantShortcuts -RootPath $rootPath
    Write-Info ""
    
    # 总结
    Write-Info "========================================"
    Write-Info "安装完成总结"
    Write-Info "========================================"
    Write-Info ""
    
    if ($cadBuildSuccess -and $cadRegSuccess) {
        Write-Success "�?AutoCAD插件: 构建成功，注册成�?
    } elseif ($cadBuildSuccess) {
        Write-Warning "�?AutoCAD插件: 构建成功，注册失�?
    } else {
        Write-Error "�?AutoCAD插件: 构建失败"
    }
    
    if ($swBuildSuccess -and $swLoaderBuildSuccess -and $swRegSuccess) {
        Write-Success "�?SolidWorks插件: 构建成功，注册成�?
    } elseif ($swBuildSuccess -and $swLoaderBuildSuccess) {
        Write-Warning "�?SolidWorks插件: 构建成功，注册失�?
    } else {
        Write-Error "�?SolidWorks插件: 构建失败"
    }
    
    Write-Info ""
    Write-Info "桌面快捷方式已创建，可以直接启动CAD或SolidWorks使用插件"
    Write-Info ""
    
    Read-Host "按Enter键退�?
}

# 执行主函�?Main


