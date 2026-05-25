@echo off
chcp 65001 >nul
setlocal

set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
set "INSTALL_PATH="

if exist "%VSWHERE%" (
    for /f "usebackq delims=" %%I in (`"%VSWHERE%" -latest -property installationPath`) do set "INSTALL_PATH=%%I"
)

if not defined INSTALL_PATH (
    echo [错误] 未检测到 Visual Studio 安装。
    pause
    exit /b 1
)

echo ========================================
echo  补装 MFC 组件（CRX 插件必需）
echo ========================================
echo.
echo 检测到安装路径: %INSTALL_PATH%
echo.
echo 请在安装程序界面中：
echo   1. 点击「修改」
echo   2. 切换到「单个组件」
echo   3. 勾选与当前工具集对应的 MFC，例如：
echo      - VS 2025/2026：用于最新 v145 生成工具的 C++ MFC（x86 和 x64）
echo      - VS 2022：用于最新 v143 生成工具的 C++ MFC（x86 和 x64）
echo   4. 点击「修改」完成安装
echo.
echo 旧电脑仅支持 v143 时，请把 BuildProfile.props 改为 VS2022-CAXA2015
echo.
pause
start "" "%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\setup.exe" modify --installPath "%INSTALL_PATH%"
