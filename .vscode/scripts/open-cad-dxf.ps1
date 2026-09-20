param(
    [Parameter(Mandatory = $true)]
    [string]$FilePath
)

$ErrorActionPreference = "Stop"

$full = [IO.Path]::GetFullPath($FilePath)
if (-not (Test-Path -LiteralPath $full)) {
    throw "DXF 不存在：$full"
}
$name = [IO.Path]::GetFileName($full)

function Get-AcadApp {
    try {
        return [Runtime.InteropServices.Marshal]::GetActiveObject("AutoCAD.Application")
    } catch {
        return $null
    }
}

function Find-AcadExe {
    $candidates = @(
        $env:AUTOCAD_EXE,
        "D:\cad\AutoCAD 2023\acad.exe",
        "${env:ProgramFiles}\Autodesk\AutoCAD 2023\acad.exe",
        "${env:ProgramFiles}\Autodesk\AutoCAD 2022\acad.exe",
        "D:\autocad\autocad\AutoCAD 2022\acad.exe"
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique
    foreach ($c in $candidates) {
        if (Test-Path -LiteralPath $c) { return $c }
    }
    $proc = Get-Process -Name acad -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($proc -and $proc.Path -and (Test-Path -LiteralPath $proc.Path)) {
        return $proc.Path
    }
    foreach ($root in @(
        "HKCU:\Software\Classes",
        "HKLM:\Software\Classes",
        "Registry::HKEY_CLASSES_ROOT"
    )) {
        try {
            $prog = (Get-ItemProperty -LiteralPath "$root\.dxf" -ErrorAction Stop)."(default)"
            if (-not $prog) { continue }
            $cmd = (Get-ItemProperty -LiteralPath "$root\$prog\shell\open\command" -ErrorAction Stop)."(default)"
            if ($cmd -match '"([^"]*acad\.exe)"') { return $Matches[1] }
            if ($cmd -match '(?i)([a-z]:\\[^"]*acad\.exe)') { return $Matches[1] }
        } catch { }
    }
    return $null
}

function Test-DocIsTarget($doc) {
    if (-not $doc) { return $false }
    try {
        $dn = [string]$doc.Name
        if ($dn -and ($dn -ieq $name)) { return $true }
    } catch { }
    try {
        $fp = [string]$doc.FullName
        if ($fp -and (([IO.Path]::GetFullPath($fp)) -ieq $full)) { return $true }
    } catch { }
    return $false
}

function Find-OpenTarget($acad) {
    try {
        foreach ($d in @($acad.Documents)) {
            if (Test-DocIsTarget $d) { return $d }
        }
    } catch { }
    return $null
}

function Wait-Acad([datetime]$deadline) {
    while ((Get-Date) -lt $deadline) {
        $app = Get-AcadApp
        if ($app) { return $app }
        Start-Sleep -Milliseconds 400
    }
    return $null
}

function Zoom-Target($acad) {
    try { $acad.Visible = $true } catch { }
    try { $acad.ZoomExtents() } catch { }
}

$deadline = (Get-Date).AddSeconds(75)
$acad = Get-AcadApp
$startedFresh = $false

if (-not $acad) {
    $already = Get-Process -Name acad -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($already) {
        $acad = Wait-Acad $deadline
        if (-not $acad) {
            throw "AutoCAD 进程在运行，但 COM 未就绪"
        }
    } else {
        $exe = Find-AcadExe
        if (-not $exe) {
            throw "找不到 acad.exe，无法打开 $full"
        }
        # CreateProcess 直接带文件，避免 ShellExecute/DDE 在冷启动时把同一 DXF 打开两次。
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $exe
        $psi.Arguments = '"' + $full + '"'
        $psi.UseShellExecute = $false
        [void][Diagnostics.Process]::Start($psi)
        $startedFresh = $true
        $acad = Wait-Acad $deadline
        if (-not $acad) {
            throw "AutoCAD 启动超时，未打开 $full"
        }
    }
}

try { $acad.Visible = $true } catch { }

if (-not $startedFresh) {
    $existing = Find-OpenTarget $acad
    if ($existing) {
        try { $existing.Activate() } catch { }
    } else {
        $opened = $false
        while ((Get-Date) -lt $deadline) {
            try {
                [void]$acad.Documents.Open($full)
                $opened = $true
                break
            } catch {
                Start-Sleep -Milliseconds 400
            }
        }
        if (-not $opened) {
            throw "AutoCAD 已在运行，但打开失败：$full"
        }
    }
} else {
    while ((Get-Date) -lt $deadline) {
        try {
            if (Test-DocIsTarget $acad.ActiveDocument) { break }
            if (Find-OpenTarget $acad) { break }
        } catch { }
        Start-Sleep -Milliseconds 400
    }
}

Zoom-Target $acad
Write-Output "opened $full"
