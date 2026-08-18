@echo off
chcp 65001 >nul
setlocal enabledelayedexpansion

set "PROJECT_DIR=%~dp0"
set "MSBUILD="
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"

if defined MSBUILD_EXE_PATH if exist "%MSBUILD_EXE_PATH%" set "MSBUILD=%MSBUILD_EXE_PATH%"
if not defined MSBUILD if exist "D:\vs\MSBuild\Current\Bin\MSBuild.exe" set "MSBUILD=D:\vs\MSBuild\Current\Bin\MSBuild.exe"
if not defined MSBUILD if exist "F:\vsstudio\MSBuild\Current\Bin\MSBuild.exe" set "MSBUILD=F:\vsstudio\MSBuild\Current\Bin\MSBuild.exe"

if exist "%VSWHERE%" (
    for /f "usebackq delims=" %%I in (`"%VSWHERE%" -latest -requires Microsoft.Component.MSBuild -find MSBuild\**\Bin\MSBuild.exe`) do (
        if exist "%%I" set "MSBUILD=%%I"
    )
)

if not defined MSBUILD (
    for %%P in (
        "%ProgramFiles%\Microsoft Visual Studio\2022\*\MSBuild\Current\Bin\MSBuild.exe"
        "%ProgramFiles(x86)%\Microsoft Visual Studio\2022\*\MSBuild\Current\Bin\MSBuild.exe"
    ) do (
        for %%F in (%%P) do if exist "%%F" set "MSBUILD=%%F"
    )
)

if not defined MSBUILD (
    where msbuild >nul 2>&1
    if not errorlevel 1 for /f "delims=" %%I in ('where msbuild') do set "MSBUILD=%%I"
)

if not defined MSBUILD (
    echo [错误] 未找到 MSBuild。请安装 Visual Studio 或 Build Tools（含 C++ 桌面开发）。
    pause
    exit /b 1
)

echo 使用 MSBuild: %MSBUILD%
echo 正在编译 mycaxa (Debug-VS2026 ^| x64, 工具集 v145)...
echo 提示: 旧电脑仅装 v143 MFC 时，把下面的 CONFIG 改成 Debug-VS2022
echo.

rem 编译配置：与 mycaxa.sln 中解决方案配置同名（Debug-VS2026 / Debug-VS2022 / Debug）
set "CONFIG=Debug-VS2026"
"%MSBUILD%" "%PROJECT_DIR%mycaxa.vcxproj" /p:Configuration=%CONFIG% /p:Platform=x64 /t:Rebuild /v:minimal

if errorlevel 1 (
    echo.
    echo [失败] 若提示 MSB8041 / 找不到 afx*.h：
    echo   1. 运行 add_mfc.bat 安装与当前工具集匹配的 MFC（v145 或 v143）
    echo   2. VS 2022 旧电脑：把脚本里 CONFIG 改为 Debug-VS2022，并安装 v143 MFC
    pause
    exit /b 1
)

set "OUTPUT=%PROJECT_DIR%x64\%CONFIG%\mycaxa.crx"
if exist "%OUTPUT%" (
    echo.
    echo [成功] 已生成: %OUTPUT%
    echo.
    echo 在 CAXA 中加载插件（.crx 是插件，不能按 F5 直接运行）：
    echo   1. 启动 CAXA
    echo   2. 命令行输入 CRXLOAD，选择上述 mycaxa.crx
    echo   3. 运行命令 CrossCenter
    echo.
    echo 若要用 F5 启动 CAXA：在 configs\*.props 中设置 CAXA_HOST，BuildProfile.props 选对配置。
) else (
    echo.
    echo [警告] 编译完成但未找到输出文件，请检查 x64\%CONFIG% 目录。
)

echo.
pause
