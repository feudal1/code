# Sync E:\code repos (Gitee feudal_1) to GitHub feudal1.
# - Creates the GitHub repo with the same visibility if missing (mandatory-private list stays private).
# - Adds/updates the `github` remote, pushes the Gitee default branch first, then all branches and tags.
# - Safe to re-run: pushes are normal (non-force) pushes.
param(
    [switch]$SkipPush,
    [int]$MaxBlockMinutes = 100,
    # Stop at the first "secondary rate limit" on repo creation instead of sleeping/retrying.
    [switch]$StopOnBlock,
    # Push visibility/description corrections from Gitee to already-existing GitHub repos.
    [switch]$FixMeta,
    # Skip repos that do not exist on GitHub yet (push existing ones only).
    [switch]$SkipCreate
)

$ErrorActionPreference = 'Continue'
$env:GIT_TERMINAL_PROMPT = '0'
$Root = 'E:\code'
$MandatoryPrivate = @('stock-sim-qqbot', 'qqbot-android', 'private-data', 'ai-memory', 'as', 'solidgai')
$Owner = 'feudal1'
# Repos that push over SSH (port 443) because their HTTPS pushes keep getting reset mid-upload.
# They have a deploy key (title "feudal-mirror-local ...") for this machine's ~/.ssh/id_ed25519.
$SshRepos = @('feudalworld-assets')
$sshKey = Join-Path $env:USERPROFILE '.ssh\id_ed25519'
if (Test-Path $sshKey) {
    $env:GIT_SSH_COMMAND = "ssh -p 443 -o StrictHostKeyChecking=accept-new -o IdentitiesOnly=yes -i `"$sshKey`""
}

function Write-Log([string]$msg) {
    Write-Host ("[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $msg)
}

function Get-GhHeaders {
    $cred = 'url=https://github.com' | git credential fill 2>$null
    $pw = ($cred | Select-String '^password=').Line -replace '^password=', ''
    if (-not $pw) { throw 'No GitHub credential available' }
    return @{ Authorization = "Bearer $pw"; 'User-Agent' = 'feudal-mirror'; Accept = 'application/vnd.github+json' }
}

function Invoke-GhApi {
    param([string]$Method, [string]$Uri, $Body = $null)
    $headers = Get-GhHeaders
    try {
        $p = @{ Method = $Method; Uri = $Uri; Headers = $headers; TimeoutSec = 60 }
        if ($null -ne $Body) {
            # Windows PowerShell 5.1 encodes a string body with the ANSI code page, which breaks
            # non-ASCII descriptions (GitHub replies "Problems parsing JSON"). Send UTF-8 bytes instead.
            $json = ($Body | ConvertTo-Json -Compress -Depth 5)
            $p.Body = [System.Text.Encoding]::UTF8.GetBytes($json)
            $p.ContentType = 'application/json; charset=utf-8'
        }
        $resp = Invoke-RestMethod @p
        return @{ Ok = $true; Status = 200; Data = $resp; Error = '' }
    }
    catch {
        $code = 0
        try { $code = [int]$_.Exception.Response.StatusCode } catch { }
        $msg = ''
        try { $msg = $_.ErrorDetails.Message } catch { }
        if (-not $msg) { $msg = $_.Exception.Message }
        return @{ Ok = $false; Status = $code; Data = $null; Error = $msg }
    }
}

function Invoke-GitPush {
    param([string]$Path, [string[]]$PushArgs, [string]$Label)
    # GitHub HTTPS is flaky here (schannel handshake failures). Retry a few times, and on
    # alternating attempts bypass the local git proxy (which sometimes makes the handshake worse).
    $delays = @(5, 15, 30, 30, 30, 30, 30)
    $maxAttempt = $delays.Count
    for ($i = 0; $i -le $maxAttempt; $i++) {
        $gitArgs = @()
        if ($i % 2 -eq 1) { $gitArgs = @('-c', 'http.proxy=', '-c', 'https.proxy=') }
        $out = git @gitArgs -C $Path push -q @PushArgs 2>&1
        $code = $LASTEXITCODE
        if ($code -eq 0) { return 0 }
        $txt = (($out | Out-String) -replace '\r?\n', ' ').Trim()
        $transient = $txt -match 'schannel|SSL/TLS|handshake|Could not resolve|Connection|timed out|early EOF|RPC failed|remote end hung up|operation was aborted|unexpected disconnect|The requested URL returned error: 5'
        if (-not $transient -or $i -ge $maxAttempt) {
            Write-Log "push $Label failed (exit $code): $txt"
            return $code
        }
        $w = if ($i -lt $delays.Count) { $delays[$i] } else { 30 }
        Write-Log "push $Label transient failure (exit $code), retry in ${w}s"
        Start-Sleep -Seconds $w
    }
    return 1
}

function New-GhRepo {
    param([string]$Name, [bool]$Private, [string]$Description)
    $deadline = (Get-Date).AddMinutes($MaxBlockMinutes)
    $waits = @(180, 300, 480, 600)
    $i = 0
    while ($true) {
        $r = Invoke-GhApi -Method Post -Uri "https://api.github.com/user/repos" -Body @{
            name = $Name; private = $Private; description = $Description
            has_issues = $true; has_wiki = $false; has_projects = $false
        }
        if ($r.Ok) { return $true }
        if ($r.Status -eq 422 -and $r.Error -match 'already exists') { return $true }
        if ($r.Error -match 'secondary rate limit') {
            if ($StopOnBlock) {
                $script:CreateBlocked = $true
                Write-Log "creation blocked for $Name - stopping (run again later)"
                return $false
            }
            if ((Get-Date) -gt $deadline) {
                Write-Log "CREATE TIMEOUT $Name (still rate limited after $MaxBlockMinutes min)"
                return $false
            }
            $w = $waits[[Math]::Min($i, $waits.Count - 1)]
            $i++
            Write-Log "creation blocked for $Name, sleeping ${w}s"
            Start-Sleep -Seconds $w
            continue
        }
        Write-Log "CREATE FAIL $Name status=$($r.Status) err=$($r.Error)"
        return $false
    }
}

# ---- Gitee repo metadata (visibility + default branch) ----
$gmap = @{}
$tok = (Get-Content 'E:\code\gitee_token.txt')[1].Trim()
for ($attempt = 1; $attempt -le 3; $attempt++) {
    $tmpMap = @{}
    try {
        for ($p = 1; $p -le 10; $p++) {
            $page = Invoke-RestMethod -Uri "https://gitee.com/api/v5/user/repos?access_token=$tok&type=all&per_page=100&page=$p" -TimeoutSec 60
            if (-not $page) { break }
            foreach ($x in $page) { $tmpMap[$x.name] = $x }
            if ($page.Count -lt 100) { break }
        }
        # PS 5.1 decodes Gitee's UTF-8 response as Latin-1, so descriptions arrive as mojibake.
        # Re-decode them to real Unicode (skip anything that would produce U+FFFD).
        foreach ($k in @($tmpMap.Keys)) {
            $raw = [string]$tmpMap[$k].description
            if ($raw -match '[^\x00-\x7F]') {
                try {
                    $candidate = [System.Text.Encoding]::UTF8.GetString([System.Text.Encoding]::GetEncoding(28591).GetBytes($raw))
                    if ($candidate -notmatch [char]0xFFFD) { $tmpMap[$k].description = $candidate }
                }
                catch { }
            }
        }
        $gmap = $tmpMap
        break
    }
    catch {
        Write-Log "WARN Gitee repo list attempt $attempt failed: $($_.Exception.Message)"
        Start-Sleep -Seconds 5
    }
}
if ($gmap.Count -eq 0) {
    Write-Log 'WARN could not read Gitee repo list; treating unknown repos as private'
}

# ---- Discover local repos ----
$targets = @()
$seenCommon = @{}
Get-ChildItem $Root -Directory -Force | ForEach-Object {
    $full = $_.FullName
    if (-not (Test-Path (Join-Path $full '.git'))) { return }
    # A repo's Gitee remote is not always called "origin" (e.g. voice-training uses "gitee").
    $remoteLines = git -C $full remote -v 2>$null
    $hit = $remoteLines | Where-Object { $_ -match 'gitee\.com[:/]feudal_1/' } | Select-Object -First 1
    if (-not $hit) { return }
    $m = [regex]::Match($hit, 'gitee\.com[:/]feudal_1/([^/\s]+?)(\.git)?\s')
    if (-not $m.Success) { return }
    $name = $m.Groups[1].Value
    $common = (git -C $full rev-parse --git-common-dir 2>$null)
    if (-not $common) { return }
    if ([System.IO.Path]::IsPathRooted($common)) {
        $commonFull = [System.IO.Path]::GetFullPath($common)
    }
    else {
        $commonFull = [System.IO.Path]::GetFullPath((Join-Path $full $common))
    }
    if ($seenCommon.ContainsKey($commonFull)) { return }   # worktree of an already-seen repo
    $seenCommon[$commonFull] = $true
    $targets += [pscustomobject]@{ Name = $name; Path = $full }
}
# superproject "code"
$rootUrl = (git -C $Root remote get-url origin 2>$null)
if ($rootUrl -match 'gitee\.com[:/]feudal_1/code(\.git)?$') {
    $targets += [pscustomobject]@{ Name = 'code'; Path = $Root }
}

# ---- Order: small repos first, large repos last ----
$targets = $targets | Sort-Object {
    $o = @{}
    (git -C $_.Path count-objects -v 2>$null) | ForEach-Object { $k, $v = $_ -split ':\s*', 2; $o[$k] = $v }
    ([double]$o['size-pack']) + ([double]$o['size'])
}

Write-Log ("targets: " + (($targets | ForEach-Object { $_.Name }) -join ', '))

$summary = @()
foreach ($t in $targets) {
    $name = $t.Name; $path = $t.Path
    $info = $gmap[$name]
    $priv = if ($info) { ($MandatoryPrivate -contains $name) -or [bool]($info.private) } else { $true }
    $desc = if ($info) { [string]$info.description } else { '' }
    if ($desc.Length -gt 350) { $desc = $desc.Substring(0, 350) }
    $defBranch = if ($info) { [string]$info.default_branch } else { '' }

    $gh = Invoke-GhApi -Method Get -Uri "https://api.github.com/repos/$Owner/$name"
    if ($gh.Ok) {
        $metaDirty = ([bool]$gh.Data.private -ne $priv)
        if ($metaDirty) {
            $msg = "visibility mismatch for $name (github private=$($gh.Data.private), wanted private=$priv)"
            Write-Log ($msg + $(if ($FixMeta) { ' - fixing' } else { ' - not changing automatically' }))
        }
        if ($FixMeta -and $gmap.ContainsKey($name)) {
            $patch = @{}
            if ($metaDirty) { $patch.private = $priv }
            $ghDesc = [string]$gh.Data.description
            if ($ghDesc -ne $desc) { $patch.description = $desc }
            if ($patch.Count -gt 0) {
                $pr = Invoke-GhApi -Method Patch -Uri "https://api.github.com/repos/$Owner/$name" -Body $patch
                if ($pr.Ok) {
                    Write-Log "metadata updated for ${name}: $((($patch.Keys | Sort-Object) -join ','))"
                }
                else {
                    Write-Log "metadata update FAILED for $name status=$($pr.Status) err=$($pr.Error)"
                }
                Start-Sleep -Seconds 2
            }
        }
        $state = 'exists'
    }
    elseif ($gh.Status -eq 404) {
        if ($SkipCreate) {
            Write-Log "missing on GitHub, skipping: $name"
            $summary += "$name MISSING"
            continue
        }
        if (-not (New-GhRepo -Name $name -Private $priv -Description $desc)) {
            $summary += "$name CREATE-FAILED"
            if ($script:CreateBlocked) { break }
            continue
        }
        $state = 'created'
        Write-Log "created $name (private=$priv)"
        Start-Sleep -Seconds 12   # keep well under GitHub's content-creation rate limit
    }
    else {
        Write-Log "repo lookup failed for $name status=$($gh.Status) err=$($gh.Error)"
        $summary += "$name LOOKUP-FAILED"
        continue
    }

    if ($SkipPush) { $summary += "$name $state (no push)"; continue }

    $remoteUrl = if ($SshRepos -contains $name) { "ssh://git@ssh.github.com:443/$Owner/$name.git" } else { "https://github.com/$Owner/$name.git" }
    git -C $path remote get-url github 2>$null | Out-Null
    if ($LASTEXITCODE -ne 0) {
        git -C $path remote add github $remoteUrl 2>$null | Out-Null
    }
    else {
        git -C $path remote set-url github $remoteUrl 2>$null | Out-Null
    }

    # default branch first (GitHub sets the repo default from the first branch pushed)
    $curBranch = (git -C $path symbolic-ref --short HEAD 2>$null)
    $pushDef = $defBranch
    if (-not $pushDef) { $pushDef = $curBranch }
    $hasDef = $false
    if ($pushDef) { $hasDef = [bool](git -C $path rev-parse --verify --quiet "refs/heads/$pushDef") }
    if ($hasDef) {
        $p1 = Invoke-GitPush -Path $path -PushArgs @('github', "refs/heads/${pushDef}:refs/heads/${pushDef}") -Label "$name default"
    }
    elseif ($curBranch) {
        $p1 = Invoke-GitPush -Path $path -PushArgs @('github', "refs/heads/${curBranch}:refs/heads/${curBranch}") -Label "$name default"
    }
    $p2 = Invoke-GitPush -Path $path -PushArgs @('github', '--all') -Label "$name branches"
    $p3 = Invoke-GitPush -Path $path -PushArgs @('github', '--tags') -Label "$name tags"
    $state = "$state push(def=$p1,all=$p2,tags=$p3)"
    Write-Log "$name $state"
    $summary += "$name $state"
}

Write-Log '==== summary ===='
$summary | ForEach-Object { Write-Log $_ }
