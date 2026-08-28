param(
    [string]$SolidWorksExe = $env:SOLIDWORKS_EXE
)

$ErrorActionPreference = 'Stop'

function Resolve-SolidWorksExe {
    param([string]$Preferred)

    $candidates = [System.Collections.Generic.List[string]]::new()
    function Add-Candidate([string]$value) {
        $v = ([string]$value).Trim().Trim('"')
        if (-not $v) { return }
        if ($v -notmatch '(?i)SLDWORKS\.exe$') {
            $v = Join-Path $v 'SLDWORKS.exe'
        }
        if (-not $candidates.Contains($v)) { $candidates.Add($v) }
    }

    Add-Candidate $Preferred
    Add-Candidate $env:SOLIDWORKS_EXE
    Add-Candidate "${env:ProgramFiles}\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe"
    Add-Candidate "${env:ProgramFiles(x86)}\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe"
    Add-Candidate 'D:\sw\SOLIDWORKS\SLDWORKS.exe'
    Add-Candidate 'D:\Solidwork2023\SOLIDWORKS\SLDWORKS.exe'
    Add-Candidate 'D:\SOLIDWORKS\SLDWORKS.exe'

    foreach ($appKey in @(
            'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\SLDWORKS.exe',
            'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\SLDWORKS.exe'
        )) {
        if (Test-Path -LiteralPath $appKey) {
            $item = Get-ItemProperty -LiteralPath $appKey -ErrorAction SilentlyContinue
            Add-Candidate ([string]$item.'(default)')
            Add-Candidate ([string]$item.Path)
        }
    }

    $uninstallRoots = @(
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall'
    )
    foreach ($root in $uninstallRoots) {
        if (-not (Test-Path -LiteralPath $root)) { continue }
        Get-ChildItem -LiteralPath $root -ErrorAction SilentlyContinue | ForEach-Object {
            $d = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
            $name = [string]$d.DisplayName
            if ($name -notmatch '(?i)^SOLIDWORKS \d{4}') { return }
            if ($name -match '(?i)eDrawings|File Utilities|Inspection|Visualize|Electrical|Composer|Plastics|Flow Simulation|CAM |PCB |Resources') { return }
            Add-Candidate ([string]$d.InstallLocation)
            Add-Candidate (Join-Path ([string]$d.InstallLocation) 'SOLIDWORKS')
        }
    }

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    return $null
}

$swExe = Resolve-SolidWorksExe -Preferred $SolidWorksExe

if (-not $swExe) {
    Write-Error "SLDWORKS.exe not found. Set SOLIDWORKS_EXE, or install path like D:\Solidwork2023\SOLIDWORKS\SLDWORKS.exe."
    exit 1
}

$resolvePidScript = Join-Path $PSScriptRoot 'resolve-solidworks-pid.ps1'

$running = Get-Process -Name SLDWORKS -ErrorAction SilentlyContinue | Select-Object -First 1
if ($running) {
    Write-Host "SolidWorks already running (PID $($running.Id))."
    & $resolvePidScript
    exit $LASTEXITCODE
}

Write-Host "Starting SolidWorks: $swExe"
Start-Process -FilePath $swExe | Out-Null

for ($i = 0; $i -lt 90; $i++) {
    Start-Sleep -Seconds 1
    $running = Get-Process -Name SLDWORKS -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($running) {
        Write-Host "SolidWorks started (PID $($running.Id)). Waiting for CLR host..."
        Start-Sleep -Seconds 5
        & $resolvePidScript
        exit $LASTEXITCODE
    }
}

Write-Error "SolidWorks startup timed out after 90 seconds."
exit 1
