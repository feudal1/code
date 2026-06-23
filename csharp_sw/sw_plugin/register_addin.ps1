# register_addin.ps1 - SolidWorks add-in registration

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
    Write-Host 'Click Yes in the UAC dialog.' -ForegroundColor Yellow
    Write-Host ''

    $path = $PSCommandPath.Replace("'", "''")
    $proc = Start-Process -FilePath 'powershell.exe' -ArgumentList @(
        '-NoProfile',
        '-ExecutionPolicy', 'Bypass',
        '-Command',
        "& { `$env:SW_ADDIN_REG_ELEVATED='1'; & '$path' }"
    ) -Verb RunAs -PassThru -Wait

    if ($null -eq $proc) {
        Write-Host '[FAIL] UAC denied. Registration requires administrator rights.' -ForegroundColor Red
        Wait-ForKey
        exit 1
    }
    exit $proc.ExitCode
}

try {
    $scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
    $dllPath = Join-Path $scriptDir 'sw_plugin.dll'

    Write-Host '===================================' -ForegroundColor Cyan
    Write-Host '[DEPRECATED] 请改用 sw_plugin_loader\register_addin.ps1' -ForegroundColor Yellow
    Write-Host '业务插件现由 Loader 壳 LoadFrom 加载，支持热重载。' -ForegroundColor Yellow
    Write-Host '===================================' -ForegroundColor Cyan
    Write-Host ''
    Write-Host "DLL: $dllPath" -ForegroundColor White

    if (-not (Test-Path $dllPath)) {
        Write-Host "[FAIL] DLL not found: $dllPath" -ForegroundColor Red
        Write-Host 'Place sw_plugin.dll in the same folder as this script.' -ForegroundColor Yellow
        exit 1
    }

    $regasm64 = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe'
    $regasm32 = Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\RegAsm.exe'
    $regasm = if (Test-Path $regasm64) { $regasm64 } else { $regasm32 }

    Write-Host "RegAsm: $regasm" -ForegroundColor White
    Write-Host ''

    & $regasm $dllPath /codebase
    if ($LASTEXITCODE -ne 0) {
        Write-Host ''
        Write-Host '[FAIL] Registration failed. See RegAsm output above.' -ForegroundColor Red
        Write-Host ''
        Write-Host 'Common causes:' -ForegroundColor Yellow
        Write-Host '  1. UAC was denied or account lacks admin rights'
        Write-Host '  2. .NET Framework 4.8 is not installed'
        Write-Host '  3. DLL is on a network drive; copy to a local folder first'
        Write-Host '  4. Group policy blocks writing to HKLM registry'
        exit 1
    }

    Write-Host ''
    Write-Host '[OK] Registration succeeded. Restart SolidWorks.' -ForegroundColor Green
    exit 0
}
catch {
    Write-Host ''
    Write-Host "[FAIL] Script error: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
finally {
    Wait-ForKey
}
