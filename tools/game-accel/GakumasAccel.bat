@echo off
setlocal EnableExtensions EnableDelayedExpansion
title 学园偶像大师 专属加速（只代理游戏这一个进程）

REM ============================================================
REM  配置区：一般只改这里
REM ============================================================
REM 本地代理地址（Clash / FlClash / mihomo / v2ray 的端口）
set "PROXY_HOST=127.0.0.1"
REM 端口；留空则自动探测常见端口
set "PROXY_PORT="
REM 代理类型：http（Clash 混合端口选这个，同时也兼容 socks5）或 socks5
set "PROXY_TYPE=http"
REM 模式：0 = 只给游戏进程设环境变量，完全不改系统（推荐，默认）
REM       1 = 兼容模式：再临时改 WinHTTP 系统代理，游戏退出后自动还原
set "MODE=0"
REM 游戏主程序路径；留空则依次尝试：脚本参数 > 上次记住的路径 > 弹窗选择
set "GAME_EXE="
REM ============================================================

cd /d "%~dp0"

if /i "%~1"=="--restore" (
    call :restore
    echo.
    pause
    exit /b 0
)

echo ==========================================
echo   学园偶像大师 专属加速
echo   PC 上只有这个游戏走代理，其他应用不受影响
echo ==========================================
echo.

REM ---------- 1. 找游戏程序 ----------
if not "%~1"=="" set "GAME_EXE=%~1"
if not defined GAME_EXE if exist "%~dp0game-path.txt" set /p GAME_EXE=<"%~dp0game-path.txt"
if defined GAME_EXE if not exist "%GAME_EXE%" (
    echo [!] 记录的游戏路径不存在：%GAME_EXE%
    set "GAME_EXE="
)
if not defined GAME_EXE call :pick_exe
if not defined GAME_EXE (
    echo [x] 没有选择游戏程序，放弃。
    echo.
    pause
    exit /b 1
)
echo [i] 游戏：%GAME_EXE%
if not exist "%~dp0game-path.txt" call :save_path

REM ---------- 2. 找代理端口 ----------
if not defined PROXY_PORT (
    for %%P in (7890 7897 10809 10808 7891 1080 2080 10801) do (
        if not defined PROXY_PORT call :probe %%P
    )
)
if not defined PROXY_PORT (
    echo [!] 没探测到本地代理端口。请先打开 Clash / v2ray 之类的代理客户端。
    set /p PROXY_PORT=    手动输入端口（回车取消）: 
    if not defined PROXY_PORT (
        echo [x] 没有代理端口，放弃。
        echo.
        pause
        exit /b 1
    )
)
echo [i] 代理：%PROXY_HOST%:%PROXY_PORT% (%PROXY_TYPE%)

REM ---------- 3. 只给要启动的进程设代理环境变量 ----------
if /i "%PROXY_TYPE%"=="socks5" (
    set "HTTP_PROXY=socks5h://%PROXY_HOST%:%PROXY_PORT%"
    set "HTTPS_PROXY=socks5h://%PROXY_HOST%:%PROXY_PORT%"
    set "ALL_PROXY=socks5h://%PROXY_HOST%:%PROXY_PORT%"
) else (
    set "HTTP_PROXY=http://%PROXY_HOST%:%PROXY_PORT%"
    set "HTTPS_PROXY=http://%PROXY_HOST%:%PROXY_PORT%"
    set "ALL_PROXY=http://%PROXY_HOST%:%PROXY_PORT%"
)
set "http_proxy=%HTTP_PROXY%"
set "https_proxy=%HTTPS_PROXY%"
set "all_proxy=%ALL_PROXY%"
set "NO_PROXY=localhost,127.0.0.1,::1"
set "no_proxy=%NO_PROXY%"

REM ---------- 4. 连通性自检（失败也照常启动，只是提示） ----------
for /f %%C in ('curl -s -o nul -m 8 -x "%HTTP_PROXY%" -w "%%{http_code}" https://www.gstatic.com/generate_204 2^>nul') do (
    if "%%C"=="204" (echo [i] 代理出口连通正常) else (echo [!] 代理出口返回 %%C，可能线路不通)
)

REM ---------- 5. 兼容模式：临时改 WinHTTP ----------
if "%MODE%"=="1" (
    netsh winhttp set proxy "%PROXY_HOST%:%PROXY_PORT%" >nul 2>&1
    echo [i] 兼容模式：已临时设置 WinHTTP 代理（不认环境变量的客户端靠它）
)

REM ---------- 6. 启动 ----------
echo.
echo 启动：%GAME_EXE%
start "" "%GAME_EXE%"

if "%MODE%"=="1" (
    echo.
    echo 游戏关闭后回到本窗口，按任意键还原系统代理设置并退出。
    pause >nul
    call :restore
    echo.
    pause
) else (
    echo.
    echo [OK] 已启动。代理只注入到这个进程，其他软件完全不受影响。
    echo      本窗口可以直接关掉。
    timeout /t 6 >nul
)
exit /b 0


REM ============================================================
:pick_exe
for /f "usebackq delims=" %%F in (`powershell -NoProfile -STA -Command "Add-Type -AssemblyName System.Windows.Forms ^| Out-Null; $d=New-Object System.Windows.Forms.OpenFileDialog; $d.Title='选择学园偶像大师主程序'; $d.Filter='程序 (*.exe)^|*.exe^|所有文件 (*.*)^|*.*'; if($d.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK){[Console]::Out.WriteLine($d.FileName)}"`) do set "GAME_EXE=%%F"
goto :eof

:save_path
set /p SAVE=    记住这个游戏路径吗？(Y/n): 
if /i not "%SAVE%"=="n" >"%~dp0game-path.txt" echo %GAME_EXE%
goto :eof

:probe
powershell -NoProfile -Command "$c=New-Object Net.Sockets.TcpClient; try{$c.Connect('%PROXY_HOST%',%1); exit 0}catch{exit 1}finally{if($c){$c.Dispose()}}" >nul 2>&1
if not errorlevel 1 set "PROXY_PORT=%1"
goto :eof

:restore
netsh winhttp reset proxy >nul 2>&1
echo [OK] 已还原 WinHTTP 系统代理设置。
goto :eof
