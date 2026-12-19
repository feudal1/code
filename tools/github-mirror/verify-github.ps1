# Verify the GitHub mirrors in E:\code against the local repositories / Gitee metadata.
# Read-only: only GET requests and git ls-remote.
param(
    [switch]$NoRefCheck,
    [int]$Limit = 0,
    [string[]]$Only = @(),
    [switch]$DebugRefs
)

$ErrorActionPreference = 'Continue'
$env:GIT_TERMINAL_PROMPT = '0'
$Root = 'E:\code'
$Owner = 'feudal1'
$MandatoryPrivate = @('stock-sim-qqbot', 'qqbot-android', 'private-data', 'ai-memory', 'as', 'solidgai')
$sshKey = Join-Path $env:USERPROFILE '.ssh\id_ed25519'
if (Test-Path $sshKey) {
    $env:GIT_SSH_COMMAND = "ssh -p 443 -o StrictHostKeyChecking=accept-new -o IdentitiesOnly=yes -i `"$sshKey`""
}

function Get-GhHeaders {
    $cred = 'url=https://github.com' | git credential fill 2>$null
    $pw = ($cred | Select-String '^password=').Line -replace '^password=', ''
    return @{ Authorization = "Bearer $pw"; 'User-Agent' = 'feudal-mirror'; Accept = 'application/vnd.github+json' }
}

# repo discovery: same rules as sync-github.ps1
$map = @()
$seenCommon = @{}
Get-ChildItem $Root -Directory -Force | ForEach-Object {
    $full = $_.FullName
    if (-not (Test-Path (Join-Path $full '.git'))) { return }
    $remoteLines = git -C $full remote -v 2>$null
    $hit = $remoteLines | Where-Object { $_ -match 'gitee\.com[:/]feudal_1/' } | Select-Object -First 1
    if (-not $hit) { return }
    $m = [regex]::Match($hit, 'gitee\.com[:/]feudal_1/([^/\s]+?)(\.git)?\s')
    if (-not $m.Success) { return }
    $name = $m.Groups[1].Value
    $common = (git -C $full rev-parse --git-common-dir 2>$null)
    if (-not $common) { return }
    if ([System.IO.Path]::IsPathRooted($common)) { $commonFull = [System.IO.Path]::GetFullPath($common) }
    else { $commonFull = [System.IO.Path]::GetFullPath((Join-Path $full $common)) }
    if ($seenCommon.ContainsKey($commonFull)) { return }
    $seenCommon[$commonFull] = $true
    $script:map += [pscustomobject]@{ Name = $name; Path = $full }
}
if ((git -C $Root remote -v 2>$null) -match 'gitee\.com[:/]feudal_1/code\.git') {
    $map += [pscustomobject]@{ Name = 'code'; Path = $Root }
}

if ($Only.Count -gt 0) { $map = @($map | Where-Object { $Only -contains $_.Name }) }
if ($Limit -gt 0) { $map = @($map | Select-Object -First $Limit) }

$ghList = Invoke-RestMethod -Uri "https://api.github.com/user/repos?per_page=100&affiliation=owner" -Headers (Get-GhHeaders) -TimeoutSec 60
$gh = @{}
foreach ($r in $ghList) { $gh[$r.name] = $r }

$tok = (Get-Content 'E:\code\gitee_token.txt')[1].Trim()
$gm = @{}
$page = Invoke-RestMethod -Uri "https://gitee.com/api/v5/user/repos?access_token=$tok&type=all&per_page=100&page=1" -TimeoutSec 60
foreach ($x in $page) { $gm[$x.name] = $x }

function Get-RemoteRefs([string]$Path) {
    # Alternate the configured proxy and a direct connection; GitHub HTTPS is flaky here.
    for ($i = 0; $i -lt 10; $i++) {
        $gitArgs = @()
        if ($i % 2 -eq 1) { $gitArgs = @('-c', 'http.proxy=', '-c', 'https.proxy=') }
        $o = git @gitArgs -C $Path ls-remote --heads --tags github 2>$null
        if ($LASTEXITCODE -eq 0) { return $o }
        Start-Sleep -Seconds 8
    }
    return $null
}

$bad = 0
foreach ($t in $map) {
    $n = $t.Name
    if (-not $gh.ContainsKey($n)) {
        Write-Host ("{0,-22} MISSING on GitHub" -f $n)
        $bad++
        continue
    }
    $g = $gh[$n]
    $priv = ($MandatoryPrivate -contains $n) -or ($gm[$n] -and [bool]$gm[$n].private)
    $wantVis = if ($priv) { 'private' } else { 'public' }
    $visOk = ($g.visibility -eq $wantVis)
    $wantDef = if ($gm[$n]) { [string]$gm[$n].default_branch } else { '' }
    $defOk = (-not $wantDef) -or ($g.default_branch -eq $wantDef)

    $refsOk = $true
    $diffNote = ''
    $nLocal = 0; $nTags = 0
    if (-not $NoRefCheck) {
        $localRefs = @(git -C $t.Path for-each-ref --format='%(refname) %(objectname)' refs/heads refs/tags 2>$null | Sort-Object)
        if ($DebugRefs) { Write-Host ("DEBUG path=[{0}] localRefs={1} first=[{2}]" -f $t.Path, $localRefs.Count, $(if ($localRefs.Count) { $localRefs[0] } else { '' })) }
        $nLocal = @($localRefs | Where-Object { $_ -match '^refs/heads/' }).Count
        $nTags = @($localRefs | Where-Object { $_ -match '^refs/tags/' }).Count
        $remoteRaw = Get-RemoteRefs $t.Path
        if ($null -eq $remoteRaw) {
            $refsOk = $false
            $diffNote = 'ls-remote failed'
        }
        else {
            $remoteRefs = @($remoteRaw | ForEach-Object {
                    $p = $_ -split '\s+'
                    if ($p[1] -notmatch '\^\{\}$') { '{0} {1}' -f $p[1], $p[0] }
                } | Sort-Object)
            if (($localRefs -join "`n") -ne ($remoteRefs -join "`n")) {
                $missing = @($localRefs | Where-Object { $remoteRefs -notcontains $_ })
                $extra = @($remoteRefs | Where-Object { $localRefs -notcontains $_ })
                if ($missing.Count -gt 0) {
                    $refsOk = $false
                    $diffNote = 'not on GitHub: ' + (($missing | Select-Object -First 4) -join '; ')
                }
                if ($extra.Count -gt 0) {
                    # Extra remote refs (e.g. branches from Gitee that the local clone has not checked out)
                    # are reported but are not counted as a missing mirror.
                    $diffNote = ($diffNote + ' extra on GitHub: ' + (($extra | Select-Object -First 4) -join '; ')).Trim()
                }
            }
        }
    }
    $ok = $visOk -and $defOk -and $refsOk
    if (-not $ok) { $bad++ }
    $visText = if ($visOk) { $g.visibility } else { "want $wantVis, got $($g.visibility)" }
    $defText = if ($defOk) { $g.default_branch } else { "want $wantDef, got $($g.default_branch)" }
    Write-Host ("{0,-22} vis={1,-26} def={2,-22} refs={3,-8} heads={4} tags={5} {6}" -f `
            $n, $visText, $defText, $(if ($refsOk) { 'OK' } else { 'DIFF' }), $nLocal, $nTags, $diffNote)
}
Write-Host ''
Write-Host ("checked {0} repos, problems: {1}" -f $map.Count, $bad)
