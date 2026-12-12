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
REM 游戏入口默认值：DMM GAME PLAYER（游戏由它拉起，代理环境变量会传给子进程）
REM 也可直接写游戏本体 H:\idolmaster\gakumas\gakumas.exe（不带 DMM 令牌可能登不上）
set "DEFAULT_EXE=C:\Program Files\DMMGamePlayer\DMMGamePlayer.exe"
REM DMM 客户端已经在跑时，先关掉再带代理环境变量重开（否则游戏拿不到代理）
set "RESTART_LAUNCHER=1"
REM 浏览器（Edge）登录页代理：1 = 启动时临时把系统代理指向 Clash，EDGE_PROXY_MINUTES 分钟后自动还原；0 = 不自动开（需要登录时跑 EdgeProxy.bat）
set "EDGE_PROXY=0"
set "EDGE_PROXY_MINUTES=2"
REM ============================================================

set "PATH_FILE=%~dp0game-path.txt"
set "GAME_NAME=gakumas.exe"
cd /d "%~dp0"

if /i "%~1"=="--restore" (
    call :restore
    call :browser_proxy_off
    echo.
    pause
    exit /b 0
)

echo ==========================================
echo   学园偶像大师 专属加速
echo   PC 上只有这个游戏走代理，其他应用不受影响
echo ==========================================
echo.

REM ---------- 0. 游戏已经在跑就不重复启动 ----------
call :proc_running %GAME_NAME%
if not errorlevel 1 (
    echo [i] %GAME_NAME% 已经在运行，不需要再加速启动。
    echo.
    pause
    exit /b 0
)

REM ---------- 1. 找入口程序 ----------
if not "%~1"=="" set "GAME_EXE=%~1"
if not defined GAME_EXE if exist "%PATH_FILE%" set /p GAME_EXE=<"%PATH_FILE%"
if defined GAME_EXE if not exist "%GAME_EXE%" (
    echo [!] 记住的入口已失效：%GAME_EXE%
    set "GAME_EXE="
    if exist "%PATH_FILE%" del "%PATH_FILE%" >nul 2>&1
)
if not defined GAME_EXE set "GAME_EXE=%DEFAULT_EXE%"
if not defined GAME_EXE call :pick_exe
if not defined GAME_EXE (
    echo [x] 没有选择游戏入口，放弃。
    echo.
    pause
    exit /b 1
)
for %%E in ("%GAME_EXE%") do set "EXE_NAME=%%~nxE"
echo [i] 入口：%GAME_EXE%
if not exist "%PATH_FILE%" (
    >"%PATH_FILE%" echo %GAME_EXE%
    echo [i] 已记住入口，下次直接用（要换就删掉 game-path.txt）
)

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

REM ---------- 3. 只给接下来这个进程设代理环境变量 ----------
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

REM 出口国家自检：DMM 只认日本 IP
set "EXIT_CC=?"
for /f %%G in ('powershell -NoProfile -Command "try{(Invoke-RestMethod -Proxy 'http://%PROXY_HOST%:%PROXY_PORT%' -Uri 'https://api.ip.sb/geoip' -TimeoutSec 10).country_code}catch{'?'}"') do set "EXIT_CC=%%G"
if /i "%EXIT_CC%"=="JP" (
    echo [i] 代理出口：日本
) else (
    echo [!] 代理出口国家：%EXIT_CC%  （DMM 需要日本地址）
    echo     请在 Clash 里把「舰C」或「节点选择」切到日本节点后重试。
)

REM DMM 客户端是 Electron：Windows 上不认 HTTP_PROXY 环境变量，要 Chromium 的 --proxy-server
set "PROXY_ARGS="
if /i "%EXE_NAME%"=="DMMGamePlayer.exe" set "PROXY_ARGS=--proxy-server=%HTTP_PROXY%"

REM ---------- 5. DMM 客户端已在运行：先关掉，不然游戏继承不到代理 ----------
call :proc_running %EXE_NAME%
if not errorlevel 1 (
    if "%RESTART_LAUNCHER%"=="1" (
        echo [!] %EXE_NAME% 已经在运行，它拉起的游戏拿不到这次设置的代理。
        set /p KILLIT=    先关掉客户端再带代理重开吗？（Y/n）: 
        if /i "!KILLIT!"=="n" (
            echo [i] 保持原样启动（游戏不会走代理）。
        ) else (
            echo [i] 关闭 %EXE_NAME% ...
            taskkill /IM "%EXE_NAME%" /T /F >nul 2>&1
            ping -n 3 127.0.0.1 >nul
        )
    ) else (
        echo [!] %EXE_NAME% 已在运行，游戏将继承旧进程的环境（不走代理）。
    )
)

REM ---------- 6. 浏览器（Edge）登录页也走代理 ----------
if "%EDGE_PROXY%"=="1" (
    call :browser_proxy_on
)

REM ---------- 7. 兼容模式：临时改 WinHTTP ----------
if "%MODE%"=="1" (
    netsh winhttp set proxy "%PROXY_HOST%:%PROXY_PORT%" >nul 2>&1
    echo [i] 兼容模式：已临时设置 WinHTTP 代理（不认环境变量的客户端靠它）
)

REM ---------- 7. 启动 ----------
echo.
echo 启动：%GAME_EXE% %PROXY_ARGS%
start "" "%GAME_EXE%" %PROXY_ARGS%

if "%MODE%"=="1" (
    echo.
    echo 游戏关闭后回到本窗口，按任意键还原系统代理设置并退出。
    pause >nul
    call :restore
    echo.
    pause
) else (
    echo.
    echo [OK] 已启动。游戏/客户端只从这里拿代理，其他软件不受影响。
    if "%EDGE_PROXY%"=="1" echo [i] Edge 等浏览器也临时走代理，%EDGE_PROXY_MINUTES% 分钟后自动还原（立刻还原：GakumasAccel.bat --restore）
    if "%EDGE_PROXY%"=="0" echo [i] 浏览器（Edge）这次不走代理；DMM 登录页打不开时先跑 EdgeProxy.bat 再登录
    ping -n 9 127.0.0.1 >nul
)
exit /b 0


REM ============================================================
:pick_exe
for /f "usebackq delims=" %%F in (`powershell -NoProfile -STA -Command "Add-Type -AssemblyName System.Windows.Forms ^| Out-Null; $d=New-Object System.Windows.Forms.OpenFileDialog; $d.Title='选择学园偶像大师入口（DMMGamePlayer.exe 或 gakumas.exe）'; $d.Filter='程序 (*.exe)^|*.exe^|所有文件 (*.*)^|*.*'; if($d.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK){[Console]::Out.WriteLine($d.FileName)}"`) do set "GAME_EXE=%%F"
goto :eof

:save_path
if not defined GAME_EXE goto :eof
set /p SAVE=    记住这个入口吗？(Y/n): 
if /i not "%SAVE%"=="n" >"%PATH_FILE%" echo %GAME_EXE%
goto :eof

REM 进程在跑返回 0，没跑返回 1
:proc_running
tasklist /FI "IMAGENAME eq %1" /NH 2>nul | find /i "%1" >nul
goto :eof

:probe
powershell -NoProfile -Command "$c=New-Object Net.Sockets.TcpClient; try{$c.Connect('%PROXY_HOST%',%1); exit 0}catch{exit 1}finally{if($c){$c.Dispose()}}" >nul 2>&1
if not errorlevel 1 set "PROXY_PORT=%1"
goto :eof

:restore
netsh winhttp reset proxy >nul 2>&1
echo [OK] 已还原 WinHTTP 系统代理设置。
goto :eof

REM 浏览器（Edge）用的系统代理：写 HKCU Internet Settings，用完还原
:browser_proxy_on
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0browser-proxy.ps1" -Port %PROXY_PORT%
start "" conhost --headless powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0browser-proxy.ps1" -Off -AfterMinutes %EDGE_PROXY_MINUTES% >nul 2>&1
goto :eof

:browser_proxy_off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0browser-proxy.ps1" -Off
goto :eof
