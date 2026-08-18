@echo off
chcp 936 >nul
setlocal EnableExtensions
title DeepSeek Harness Web - 一键启动

rem ======================================================================
rem  DSH-Web 一键启动脚本（桌面版脚本的仓库版，适用于新电脑 / 已有环境）
rem
rem  1. 自动识别本机是否已下载 deepseek-harness 仓库：
rem        - 已有：直接使用，不再重复克隆
rem        - 没有：自动 git clone（默认克隆到本仓库的【同级目录】，
rem          绝不会把 deepseek-harness 克隆进本仓库内部）
rem  2. 首次使用自动执行 pnpm install 安装依赖
rem  3. 启动 DSH Web 服务并自动打开浏览器 http://127.0.0.1:3080
rem
rem  可配置项（可在本文件里修改，也可在运行前用 set 设置环境变量）：
rem    DSH_DIR            deepseek-harness 存放目录
rem                       （默认：本脚本所在目录的上一级，即仓库同级目录）
rem    DSH_REPO           克隆地址（默认官方 GitHub）
rem    DSH_FORCE_UPDATE   已存在时是否 git pull 更新（1=是，默认 0）
rem    DSH_SHALLOW        clone 时是否浅克隆（1=是，默认 1，更快）
rem ======================================================================

rem ---------------- 可配置项 ----------------
if "%DSH_DIR%"=="" (
    set "DSH_DIR=%~dp0..\deepseek-harness"
) else (
    set "DSH_DIR_OVERRIDE=1"
)
if "%DSH_REPO%"=="" set "DSH_REPO=https://github.com/deepseek-ai/deepseek-harness.git"
if "%DSH_FORCE_UPDATE%"=="" set "DSH_FORCE_UPDATE=0"
if "%DSH_SHALLOW%"=="" set "DSH_SHALLOW=1"
rem ------------------------------------------

rem ---------------- 前置检查 ----------------
where git >nul 2>nul
if errorlevel 1 (
    echo [错误] 未检测到 Git，请先安装：https://git-scm.com/downloads
    echo        安装完成后重新运行本脚本。
    pause
    exit /b 1
)

where node >nul 2>nul
if errorlevel 1 (
    echo [错误] 未检测到 Node.js，请先安装 v22 或 v24：https://nodejs.org/
    echo        安装完成后重新运行本脚本。
    pause
    exit /b 1
)

rem 提示不支持的 Node 主版本（DSH 要求 ^22.19.0 或 >=24.0.0）
for /f "tokens=1 delims=." %%v in ('node -v') do set "NODE_VER=%%v"
set "NODE_VER=%NODE_VER:v=%"
if %NODE_VER% LSS 22 (
    echo [警告] 当前 Node.js 主版本为 %NODE_VER%，DSH 要求 v22.19+ 或 v24+，可能无法启动。
)
if %NODE_VER% EQU 23 (
    echo [警告] Node.js v23 不受 DSH 支持，建议安装 v22 或 v24。
)

rem ---------------- 定位 / 克隆 deepseek-harness ----------------
rem 目标目录不存在时，先看看本机是否已有 deepseek-harness，避免重复克隆。
rem 注意：仅在没有通过环境变量显式指定 DSH_DIR 时才自动识别。
if not defined DSH_DIR_OVERRIDE (
    if not exist "%DSH_DIR%\.git" (
        for %%C in ("%USERPROFILE%\Documents\Default Project\deepseek-harness" "%USERPROFILE%\deepseek-harness" "%~dp0..\deepseek-harness") do (
            if not defined DSH_FOUND if exist "%%~C\.git" (
                set "DSH_DIR=%%~C"
                set "DSH_FOUND=1"
            )
        )
    )
)

if not exist "%DSH_DIR%\.git" (
    echo [DSH] 未找到 deepseek-harness，正在克隆到：%DSH_DIR%
    echo [DSH] 仓库地址：%DSH_REPO%
    if not exist "%DSH_DIR%" mkdir "%DSH_DIR%"
    if "%DSH_SHALLOW%"=="1" (
        git clone --depth 1 "%DSH_REPO%" "%DSH_DIR%"
    ) else (
        git clone "%DSH_REPO%" "%DSH_DIR%"
    )
    if errorlevel 1 (
        echo [错误] 克隆失败，请检查网络，或修改 DSH_REPO 为可用镜像地址。
        pause
        exit /b 1
    )
) else (
    echo [DSH] 使用已存在的 deepseek-harness：%DSH_DIR%
    if "%DSH_FORCE_UPDATE%"=="1" (
        echo [DSH] 正在更新代码（git pull）...
        pushd "%DSH_DIR%"
        git pull --ff-only
        popd
    )
)

rem ---------------- 确保 pnpm ----------------
where pnpm >nul 2>nul
if errorlevel 1 (
    echo [DSH] 未检测到 pnpm，正在通过 corepack 启用...
    call corepack enable >nul 2>&1
    call corepack prepare pnpm@11.7.0 --activate
    if errorlevel 1 (
        echo [DSH] corepack 不可用，改用 npm 全局安装 pnpm...
        call npm install -g pnpm@11.7.0
    )
    where pnpm >nul 2>nul
    if errorlevel 1 (
        echo [错误] pnpm 安装失败，请手动安装后重试：npm install -g pnpm
        pause
        exit /b 1
    )
)

rem ---------------- 首次使用安装依赖 ----------------
if not exist "%DSH_DIR%\node_modules" (
    echo [DSH] 首次运行，正在安装依赖（pnpm install），请耐心等待...
    pushd "%DSH_DIR%"
    call pnpm install
    if errorlevel 1 (
        echo [错误] 依赖安装失败。
        popd
        pause
        exit /b 1
    )
    popd
)

rem ---------------- 启动 ----------------
cd /d "%DSH_DIR%"
echo.
echo [DSH] 正在启动 DSH Web 服务...
echo [DSH] 浏览器将在数秒后自动打开 http://127.0.0.1:3080
echo [DSH] 按 Ctrl+C 可停止服务，关闭本窗口即退出。
echo.
start "" cmd /c "timeout /t 15 /nobreak >nul && start http://127.0.0.1:3080"
call pnpm dsh web
pause
