@echo off
chcp 65001 >nul
setlocal enabledelayedexpansion

set "PROJECT_DIR=%~dp0"
set "MSBUILD="

for %%P in (
    "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
    "C:\Program Files\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
    "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe"
    "C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe"
    "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe"
    "C:\Program Files (x86)\Microsoft Visual Studio\2019\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
    "C:\Program Files (x86)\Microsoft Visual Studio\2019\Community\MSBuild\Current\Bin\MSBuild.exe"
) do (
    if exist %%P (
        set "MSBUILD=%%~P"
        goto :found
    )
)

where msbuild >nul 2>&1
if not errorlevel 1 (
    for /f "delims=" %%I in ('where msbuild') do set "MSBUILD=%%I"
)

:found
if not defined MSBUILD (
    echo [错误] 未找到 MSBuild。
    echo 请先运行 install_build_tools.bat 安装编译环境。
    echo 或手动打开「Visual Studio Installer」勾选 C++ 桌面开发 + MFC。
    pause
    exit /b 1
)

echo 使用 MSBuild: %MSBUILD%
echo 正在编译 mycaxa (Debug ^| x64)...
echo.

"%MSBUILD%" "%PROJECT_DIR%mycaxa.vcxproj" /p:Configuration=Debug /p:Platform=x64 /t:Rebuild /v:minimal

if errorlevel 1 (
    echo.
    echo [失败] 编译出错，请检查上方错误信息。
    pause
    exit /b 1
)

set "OUTPUT=%PROJECT_DIR%x64\Debug\mycaxa.crx"
if exist "%OUTPUT%" (
    echo.
    echo [成功] 已生成: %OUTPUT%
    echo.
    echo 在 CAXA 中加载插件：
    echo   命令行输入 CRXLOAD
    echo   选择上述 mycaxa.crx 文件
    echo   然后运行命令 CrossCenter
) else (
    echo.
    echo [警告] 编译完成但未找到输出文件，请检查 Win32\Debug 目录。
)

echo.
pause
