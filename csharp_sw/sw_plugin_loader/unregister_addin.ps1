# unregister_addin.ps1 - Unregister SolidWorks LOADER shell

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

if ($env:SW_ADDIN_REG_ELEVATED -ne '1') {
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

    # Mirror register_addin.ps1: resolve the real loader DLL from the csproj
    # <OutputPath>. Search Debug, then Release, so unregister works regardless
    # of which configuration the user last built.
    $loaderProj = Join-Path $scriptDir 'sw_plugin_loader.csproj'
    $outDirs = @()
    if (Test-Path $loaderProj) {
        [xml]$csproj = Get-Content $loaderProj
        $outDirs = @($csproj.Project.PropertyGroup |
            Where-Object { $_.OutputPath } |
            ForEach-Object {
                try { (Resolve-Path (Join-Path $scriptDir $_.OutputPath.TrimEnd('\').TrimEnd('/'))).Path }
                catch { $null }
            } |
            Where-Object { $_ })
    }
    if ($outDirs.Count -eq 0) {
        $outDirs = @((Resolve-Path (Join-Path $scriptDir '..\sw_plugin\bin\Debug\net48')).Path)
    }
    $dllPath = $outDirs |
        ForEach-Object { Join-Path $_ 'sw_plugin_loader.dll' } |
        Where-Object { Test-Path $_ } |
        Select-Object -First 1
    if (-not $dllPath) { throw "DLL not found in any build output: $($outDirs -join '; ')" }

    $regasm64 = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe'
    $regasm = if (Test-Path $regasm64) { $regasm64 } else { Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\RegAsm.exe' }

    & $regasm $dllPath /unregister
    if ($LASTEXITCODE -ne 0) { exit 1 }
    Write-Host '[OK] Loader unregistered.' -ForegroundColor Green
    exit 0
}
catch {
    Write-Host "[FAIL] $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
finally {
    Wait-ForKey
}
