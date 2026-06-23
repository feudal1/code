# register_addin.ps1 - Register SolidWorks LOADER shell (sw_plugin_loader.dll)
# Business logic lives in core/sw_plugin.dll and can be hot-reloaded without restarting SW.

function Wait-ForKey {
    Write-Host ''
    Write-Host 'Press any key to exit...' -ForegroundColor Gray
    try {
        if ($Host.Name -eq 'ConsoleHost') {
            $null = $Host.UI.RawUI.ReadKey('NoEcho,IncludeKeyDown')
            return
        }
    } catch { }
    Read-Host 'Press Enter to exit'
}

function Test-HklmWritable {
    try {
        $name = 'SOFTWARE\_sw_addin_reg_test_' + [guid]::NewGuid().ToString('N')
        $key = [Microsoft.Win32.Registry]::LocalMachine.CreateSubKey($name)
        if ($null -eq $key) { return $false }
        $key.Close()
        [Microsoft.Win32.Registry]::LocalMachine.DeleteSubKey($name)
        return $true
    } catch {
        return $false
    }
}

if ($env:SW_ADDIN_REG_ELEVATED -ne '1' -and -not (Test-HklmWritable)) {
    Write-Host 'Requesting administrator privileges...' -ForegroundColor Yellow
    $path = $PSCommandPath.Replace("'", "''")
    $proc = Start-Process -FilePath 'powershell.exe' -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass',
        '-Command', "& { `$env:SW_ADDIN_REG_ELEVATED='1'; & '$path' }"
    ) -Verb RunAs -PassThru -Wait
    if ($null -eq $proc) { exit 1 }
    exit $proc.ExitCode
}

try {
    $scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
    $dllPath = Join-Path $scriptDir 'sw_plugin_loader.dll'

    Write-Host '===================================' -ForegroundColor Cyan
    Write-Host 'Registering SolidWorks LOADER add-in' -ForegroundColor Cyan
    Write-Host '===================================' -ForegroundColor Cyan
    Write-Host "DLL: $dllPath"

    if (-not (Test-Path $dllPath)) {
        Write-Host "[FAIL] sw_plugin_loader.dll not found. Build sw_plugin_loader project first." -ForegroundColor Red
        exit 1
    }

    $legacyDll = Join-Path $scriptDir 'core\sw_plugin.dll'
    if (Test-Path $legacyDll) {
        Write-Host ''
        Write-Host 'If you previously registered core\sw_plugin.dll directly, run:' -ForegroundColor Yellow
        Write-Host "  RegAsm.exe `"$legacyDll`" /unregister" -ForegroundColor Gray
    }

    $regasm64 = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe'
    $regasm = if (Test-Path $regasm64) { $regasm64 } else { Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\RegAsm.exe' }

    & $regasm $dllPath /codebase
    if ($LASTEXITCODE -ne 0) { exit 1 }

    Write-Host ''
    Write-Host '[OK] Loader registered. Restart SolidWorks once, then use reload-sw-plugin.ps1 for hot reload.' -ForegroundColor Green
    exit 0
}
catch {
    Write-Host "[FAIL] $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
finally {
    Wait-ForKey
}
