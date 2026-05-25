@echo off
chcp 65001 >nul
echo ========================================
echo  MyCaxa 编译环境安装（无需完整 Visual Studio）
echo ========================================
echo.
echo 将安装：Visual Studio 2022 Build Tools
echo 组件：C++ 桌面开发 + MFC(v143) + Windows SDK
echo 体积约 3~6 GB，请保持网络畅通。
echo.
echo 若已安装 VS 2025/2026，通常只需运行 add_mfc.bat 勾选 v145 MFC。
echo 旧电脑请在 BuildProfile.props 中选择 VS2022-CAXA2015。
echo.

where winget >nul 2>&1
if errorlevel 1 (
    echo [错误] 未找到 winget。请手动下载安装：
    echo https://visualstudio.microsoft.com/zh-hans/visual-cpp-build-tools/
    pause
    exit /b 1
)

echo [1/2] 安装 Build Tools 基础组件...
winget install -e --id Microsoft.VisualStudio.2022.BuildTools ^
  --accept-package-agreements --accept-source-agreements ^
  --override "--wait --passive --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended --add Microsoft.VisualStudio.Component.VC.MFC --add Microsoft.VisualStudio.Component.Windows10SDK.19041"

echo.
echo [2/2] 尝试补装 MFC（若 Build Tools 在默认路径）...
if exist "%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\setup.exe" (
    "%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\setup.exe" modify ^
      --installPath "%ProgramFiles(x86)%\Microsoft Visual Studio\2022\BuildTools" ^
      --add Microsoft.VisualStudio.Component.VC.MFC ^
      --passive --wait 2>nul
)

echo.
echo [完成] 编译环境安装结束。
echo 接下来双击运行 b.bat 即可编译 mycaxa.crx
echo.
pause
