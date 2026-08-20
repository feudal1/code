# register_addin.ps1 - Register SolidWorks LOADER shell (sw_plugin_loader.dll)
# Business logic lives in core/sw_plugin.dll and can be hot-reloaded without restarting SW.

function Wait-ForKey {
    # In non-interactive / automated scenarios (called by wrapper.cmd / Start-Process -Verb RunAs),
    # skip Read-Host to avoid hanging the powershell process. When run manually in a terminal,
    # the "press any key to exit" prompt still works.
    if ([Console]::IsInputRedirected) { return }
    if (-not [Environment]::UserInteractive) { return }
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

    # Loader DLL is intentionally emitted into sw_plugin's bin folder (see
    # sw_plugin_loader.csproj <OutputPath>), so it sits next to the core
    # sw_plugin.dll that the loader hosts via Load(byte[]). Resolve the real
    # path from the csproj so this script stays in sync if OutputPath changes.
    $loaderProj = Join-Path $scriptDir 'sw_plugin_loader.csproj'
    $outDir = $null
    if (Test-Path $loaderProj) {
        [xml]$csproj = Get-Content $loaderProj
        $cfg = if ($env:CONFIGURATION) { $env:CONFIGURATION } else { 'Debug' }
        $pg = $csproj.Project.PropertyGroup |
            Where-Object { $_.Condition -and ($_.Condition -match [regex]::Escape($cfg)) }
        if ($pg -and $pg.OutputPath) {
            $outDir = (Resolve-Path (Join-Path $scriptDir $pg.OutputPath.TrimEnd('\').TrimEnd('/'))).Path
        }
    }
    if (-not $outDir) {
        # Fallback: standard convention from current csproj.
        $outDir = (Resolve-Path (Join-Path $scriptDir '..\sw_plugin\bin\Debug\net48')).Path
    }
    $dllPath = Join-Path $outDir 'sw_plugin_loader.dll'

    Write-Host '===================================' -ForegroundColor Cyan
    Write-Host 'Registering SolidWorks LOADER add-in' -ForegroundColor Cyan
    Write-Host '===================================' -ForegroundColor Cyan
    Write-Host "DLL: $dllPath"

    if (-not (Test-Path $dllPath)) {
        # Automated flow: when user clicks UI "register plugin", they likely haven't built the loader yet.
        # Build it automatically before registering.
        if (Test-Path $loaderProj) {
            Write-Host '[INFO] sw_plugin_loader.dll not found, building sw_plugin_loader first...' -ForegroundColor Yellow
            dotnet build $loaderProj -c Debug 2>&1 | Out-Host
            if ($LASTEXITCODE -ne 0) {
                Write-Host "[FAIL] sw_plugin_loader build failed (exit=$LASTEXITCODE)" -ForegroundColor Red
                exit $LASTEXITCODE
            }
            if (-not (Test-Path $dllPath)) {
                Write-Host "[FAIL] sw_plugin_loader.dll still missing after build. Check output dir: $outDir" -ForegroundColor Red
                exit 1
            }
            Write-Host '[OK] sw_plugin_loader.dll generated' -ForegroundColor Green
        } else {
            Write-Host "[FAIL] sw_plugin_loader.dll not found. Build sw_plugin_loader project first." -ForegroundColor Red
            exit 1
        }
    }

    $legacyDll = Join-Path $scriptDir 'core\sw_plugin.dll'
    if (Test-Path $legacyDll) {
        Write-Host ''
        Write-Host 'If you previously registered core\sw_plugin.dll directly, run:' -ForegroundColor Yellow
        Write-Host "  RegAsm.exe `"$legacyDll`" /unregister" -ForegroundColor Gray
    }

    $regasm64 = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe'
    $regasm = if (Test-Path $regasm64) { $regasm64 } else { Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\RegAsm.exe' }

    # Step 1: unregister old (best-effort: on first-time registration, regasm /unregister returns non-zero
    # because there's nothing to unregister; we just continue to /codebase).
    Write-Host ''
    Write-Host '[1/2] regasm /unregister  (clean up old registration, prevent duplicates)' -ForegroundColor Cyan
    & $regasm $dllPath /unregister
    if ($LASTEXITCODE -ne 0) {
        Write-Host '      [INFO] unregister skipped (probably first-time registration)' -ForegroundColor Yellow
    } else {
        Write-Host '      [OK] unregister completed' -ForegroundColor Green
    }

    Write-Host ''
    Write-Host '[2/2] regasm /codebase     (write new registration)' -ForegroundColor Cyan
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
