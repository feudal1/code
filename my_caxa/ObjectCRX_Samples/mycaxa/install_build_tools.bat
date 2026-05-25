@echo off
chcp 65001 >nul
echo ========================================
echo  MyCaxa 编译环境安装（无需完整 Visual Studio）
echo ========================================
echo.
echo 将安装：Visual Studio 2022 Build Tools
echo 组件：C++ 桌面开发 + MFC + Windows SDK
echo 体积约 3~6 GB，请保持网络畅通。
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
echo [2/2] 补装 MFC 组件（如尚未安装）...
"C:\Program Files (x86)\Microsoft Visual Studio\Installer\setup.exe" modify ^
  --installPath "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools" ^
  --add Microsoft.VisualStudio.Component.VC.MFC ^
  --passive --wait

echo.
echo [完成] 编译环境安装结束。
echo 接下来双击运行 build.bat 即可编译 mycaxa.crx
echo.
pause
