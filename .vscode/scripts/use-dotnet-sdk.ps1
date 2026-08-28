# Dot-source this so `dotnet` resolves to an install that actually has an SDK.
# Machine-wide C:\Program Files\dotnet is often runtime-only; the SDK may live in
# %USERPROFILE%\.dotnet (dotnet-install.ps1). Invoking the runtime-only host
# yields: "No .NET SDKs were found" / "The application 'build' does not exist".

function Test-DotnetRootHasSdk([string]$dotnetRoot) {
    $sdkDir = Join-Path $dotnetRoot 'sdk'
    if (-not (Test-Path -LiteralPath $sdkDir -PathType Container)) { return $false }
    $versions = @(Get-ChildItem -LiteralPath $sdkDir -Directory -ErrorAction SilentlyContinue)
    return $versions.Count -gt 0
}

$candidates = [System.Collections.Generic.List[string]]::new()
function Add-DotnetRootCandidate([string]$value) {
    $root = ([string]$value).Trim()
    if (-not $root) { return }
    if ($root -match '(?i)dotnet\.exe$') {
        $root = Split-Path -Parent $root
    }
    if (-not $candidates.Contains($root)) { $candidates.Add($root) }
}

Add-DotnetRootCandidate $env:DOTNET_EXE_PATH
Add-DotnetRootCandidate $env:DOTNET_ROOT
Add-DotnetRootCandidate $env:DOTNET_ROOT_X64
if ($env:USERPROFILE) { Add-DotnetRootCandidate (Join-Path $env:USERPROFILE '.dotnet') }
if ($env:ProgramFiles) { Add-DotnetRootCandidate (Join-Path $env:ProgramFiles 'dotnet') }
Add-DotnetRootCandidate 'C:\Program Files\dotnet'

$chosen = $null
foreach ($root in $candidates) {
    $exe = Join-Path $root 'dotnet.exe'
    if ((Test-Path -LiteralPath $exe -PathType Leaf) -and (Test-DotnetRootHasSdk $root)) {
        $chosen = $root
        break
    }
}

if ($chosen) {
    $env:DOTNET_ROOT = $chosen
    $first = ($env:Path -split ';', 2)[0]
    if ($first -ne $chosen) {
        $env:Path = "$chosen;$env:Path"
    }
    Write-Host "==> Using .NET SDK host: $chosen" -ForegroundColor DarkGray
}
