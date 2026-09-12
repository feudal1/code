@echo off
chcp 65001 >nul 2>&1
cd /d "%~dp0"

echo ========================================
echo  Work Assistant - Register (Run as Admin)
echo ========================================
echo.
echo This script will (build already done in VM):
echo   1. Skip rebuild (DLLs are already in Z:\E\code\code\...bin\Release\net48\)
echo   2. Register SW plugin in registry
echo   3. Skip CAD plugin (AutoCAD not installed)
echo   4. Create desktop shortcuts
echo.
echo IMPORTANT: Right-click this file - "Run as administrator"
echo If UAC pops up, click "Yes"
echo At the end, press Enter to exit
echo.
pause

echo.
echo ========================================
echo  Step 0: Checking admin privileges...
echo ========================================
net session >nul 2>&1
if %ERRORLEVEL% NEQ 0 (
    echo ERROR: Not running as administrator.
    echo Please right-click install_admin.bat - "Run as administrator"
    echo.
    pause
    exit /b 1
)
echo OK, running as administrator.
echo.

echo ========================================
echo  Step 1: Verify DLLs are present
echo ========================================
set "ROOT=%~dp0"
set "LOADER_DLL=%ROOT%csharp_sw\sw_plugin\bin\Release\net48\sw_plugin_loader.dll"
set "PLUGIN_DLL=%ROOT%csharp_sw\sw_plugin\bin\Release\net48\core\sw_plugin.dll"

if not exist "%LOADER_DLL%" (
    echo [FAIL] sw_plugin_loader.dll not found:
    echo        %LOADER_DLL%
    echo.
    echo The DLLs should be in the Z:\ share from the VM build.
    echo Please make sure the VM build finished successfully.
    pause
    exit /b 1
)
if not exist "%PLUGIN_DLL%" (
    echo [FAIL] sw_plugin.dll not found:
    echo        %PLUGIN_DLL%
    pause
    exit /b 1
)
echo [OK] Found sw_plugin_loader.dll  (%LOADER_DLL%)
echo [OK] Found sw_plugin.dll         (%PLUGIN_DLL%)
echo.

echo ========================================
echo  Step 2: Copy loader DLL to expected location
echo ========================================
copy /Y "%LOADER_DLL%" "%ROOT%csharp_sw\sw_plugin_loader\sw_plugin_loader.dll" >nul
copy /Y "%ROOT%csharp_sw\sw_plugin\bin\Release\net48\register_addin.ps1" "%ROOT%csharp_sw\sw_plugin_loader\register_addin.ps1" >nul
copy /Y "%ROOT%csharp_sw\sw_plugin\bin\Release\net48\unregister_addin.ps1" "%ROOT%csharp_sw\sw_plugin_loader\unregister_addin.ps1" >nul
echo [OK] Files copied to sw_plugin_loader folder.
echo.

echo ========================================
echo  Step 3: Register SW plugin via RegAsm
echo ========================================
set "REGASM=%windir%\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe"
if not exist "%REGASM%" set "REGASM=%windir%\Microsoft.NET\Framework\v4.0.30319\RegAsm.exe"

if not exist "%REGASM%" (
    echo [FAIL] RegAsm.exe not found. .NET Framework 4.8 missing?
    pause
    exit /b 1
)

echo Using: %REGASM%
echo Registering sw_plugin_loader.dll ...
"%REGASM%" "%ROOT%csharp_sw\sw_plugin_loader\sw_plugin_loader.dll" /codebase
if %ERRORLEVEL% NEQ 0 (
    echo [FAIL] RegAsm returned error %ERRORLEVEL%.
    pause
    exit /b 1
)
echo [OK] SolidWorks plugin registered.
echo.

echo ========================================
echo  Step 4: Create desktop shortcuts
echo ========================================
set "DESK=%USERPROFILE%\Desktop"
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
    "$ws = New-Object -ComObject WScript.Shell;" ^
    "$root = (Get-Location).Path;" ^
    "if (Test-Path 'C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe') {" ^
    "  $s = $ws.CreateShortcut('%DESK%\WorkAssistant-SW.lnk');" ^
    "  $s.TargetPath = 'C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe';" ^
    "  $s.Description = 'Work Assistant - SolidWorks plugin';" ^
    "  $s.Save();" ^
    "  Write-Host '[OK] SW shortcut created.';" ^
    "} else {" ^
    "  Write-Host '[SKIP] SolidWorks not installed at standard path.';" ^
    "}" ^
    "$s2 = $ws.CreateShortcut('%DESK%\WorkAssistant-Project.lnk');" ^
    "$s2.TargetPath = '%ROOT%';" ^
    "$s2.Description = 'Work Assistant - source folder';" ^
    "$s2.Save();" ^
    "Write-Host '[OK] Project folder shortcut created.'"

echo.
echo ========================================
echo  Done. SolidWorks plugin registered.
echo.
echo  Restart SolidWorks once to load the addin.
echo  Use csharp_sw\sw_plugin_loader\unregister_addin.ps1 to uninstall later.
echo ========================================
echo.
pause