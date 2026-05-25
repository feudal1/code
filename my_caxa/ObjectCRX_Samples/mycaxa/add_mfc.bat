@echo off
chcp 65001 >nul
echo ========================================
echo  补装 MFC 组件（CRX 插件必需）
echo ========================================
echo.
echo 即将打开 Visual Studio 安装程序。
echo 请在界面中：
echo   1. 点击「修改」
echo   2. 切换到「单个组件」选项卡
echo   3. 搜索并勾选「用于最新 v143 生成工具的 C++ MFC」
echo      （x86 和 x64 都勾上更稳妥）
echo   4. 点击「修改」开始安装
echo.
echo 安装完成后，双击 build.bat 编译项目。
echo.
pause
start "" "C:\Program Files (x86)\Microsoft Visual Studio\Installer\setup.exe" modify --installPath "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools"
