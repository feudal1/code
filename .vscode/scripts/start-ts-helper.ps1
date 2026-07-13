$ErrorActionPreference = 'Continue'
$LogFile = 'C:\code\ts-helper.log'
$ErrFile = 'C:\code\ts-helper-error.log'
try { [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false) } catch {}

"$(Get-Date -Format 'o')  start-ts-helper begin" | Out-File -FilePath $LogFile -Encoding utf8

function Log([string]$msg, [string]$color = 'White') {
    Write-Host $msg -ForegroundColor $color
    "[$(Get-Date -Format 'HH:mm:ss')] $msg" | Out-File -FilePath $LogFile -Append -Encoding utf8
}

# ---- 自检:Z: 映射(必须在所有路径计算之前)----
if (-not (Get-PSDrive Z -ErrorAction SilentlyContinue)) {
    Log "==> Z: not mapped, remapping" 'Yellow'
    net use Z: '\\vmware-host\Shared Folders\E\code\code' /persistent:yes | Out-Null
    if (-not (Get-PSDrive Z -ErrorAction SilentlyContinue)) {
        Log "[FAIL] Z: remap failed" 'Red'
        Log "Press Enter to close..." 'Yellow'
        Read-Host
        exit 1
    }
}
Log "[OK] Z: mapped -> $((Get-PSDrive Z).Root)" 'Green'

# ---- 路径常量(在 Z: 确定后)----
# VM 本地独立副本：SMB 共享上 fs.watch/junction 不可靠,
# 因此 VM 这边使用本地 NTFS 副本,源码不与主机共享盘联动.
# 主机修改后,需要重新跑本脚本(或调用 update-ts-helper.ps1)同步源码到本地.
$RepoZ       = 'Z:\my_typescript'           # 主机/共享盘上的源码(只读参考)
$LocalRoot   = 'C:\code\my_typescript'       # VM 本地项目(实际跑在这)
$LocalMmDir  = Join-Path $LocalRoot 'node_modules'

Log "    RepoZ       = $RepoZ"        'DarkGray'
Log "    LocalRoot   = $LocalRoot"    'DarkGray'
Log "    LocalMmDir  = $LocalMmDir"   'DarkGray'

if (-not (Test-Path (Join-Path $RepoZ 'package.json'))) {
    Log "[FAIL] package.json not found at $RepoZ" 'Red'
    Log "Press Enter to close..." 'Yellow'
    Read-Host
    exit 1
}
Log "[OK] source on Z: present" 'Green'

# ---- 同步源码:从 Z: 共享盘复制到 VM 本地 ----
# 同步策略:package.json / package-lock.json / src / electron / server / scripts / public / vite.config.* 等
# 排除 node_modules / dist / dist-electron / .git(本地副本自己维护)
function Sync-Source {
    param([string]$Src, [string]$Dst)
    $exclude = @('node_modules', '.git', 'dist', 'dist-electron', '.vite', 'release')
    Log "==> syncing source $Src -> $Dst" 'Cyan'
    if (-not (Test-Path $Dst)) { New-Item -ItemType Directory -Force -Path $Dst | Out-Null }
    # 用 robocopy 更稳,跨盘/网络盘都支持,跳过已存在且较新的文件(/XC /XN /XO)
    $robArgs = @(
        "`"$Src`""
        "`"$Dst`""
        '/MIR'                       # 镜像(会删除目标多余文件,这就是我们想要的:完全镜像主机源码)
        '/XD', 'node_modules', '.git', 'dist', 'dist-electron', '.vite', 'release'
        '/XF', 'tsconfig.tsbuildinfo'
        '/R:3', '/W:2', '/NFL', '/NDL', '/NJH', '/NJS', '/NP'
    )
    $robocopy = robocopy @robArgs
    # robocopy 返回码 0-7 算成功,8+ 才是失败
    if ($LASTEXITCODE -ge 8) {
        Log "[FAIL] robocopy exit=$LASTEXITCODE" 'Red'
        return $false
    }
    Log "[OK] source synced" 'Green'
    return $true
}

if (-not (Sync-Source -Src $RepoZ -Dst $LocalRoot)) {
    Log "Press Enter to close..." 'Yellow'
    Read-Host
    exit 1
}

# ---- 校验关键依赖 ----
$required = @('react', 'react-dom', 'vite', 'electron', 'kill-port', 'concurrently')
$missing = @()
foreach ($p in $required) {
    $pp = Join-Path (Join-Path $LocalMmDir $p) 'package.json'
    if (-not (Test-Path -LiteralPath $pp)) { $missing += $p }
}
if ($missing.Count -gt 0) {
    Log "==> npm install (missing: $($missing -join ', '))" 'Cyan'
    Set-Location $LocalRoot

    # 国内镜像:registry + electron 二进制 + sass/node-sass 二进制 + puppeteer 二进制
    $env:NPM_CONFIG_REGISTRY        = 'https://registry.npmmirror.com'
    $env:ELECTRON_MIRROR            = 'https://npmmirror.com/mirrors/electron/'
    $env:ELECTRON_BUILDER_BINARIES_MIRROR = 'https://npmmirror.com/mirrors/electron-builder-binaries/'
    $env:PLAYWRIGHT_DOWNLOAD_HOST   = 'https://npmmirror.com/mirrors/playwright/'
    $env:PUPPETEER_DOWNLOAD_BASE_URL = 'https://npmmirror.com/mirrors/chrome-for-testing/'
    $env:SASS_BINARY_SITE           = 'https://npmmirror.com/mirrors/node-sass/'
    $env:PHANTOMJS_CDNURL           = 'https://npmmirror.com/mirrors/phantomjs/'
    $env:CHROMEDRIVER_CDNURL        = 'https://npmmirror.com/mirrors/chromedriver/'
    $env:SELENIUM_CDN_URL           = 'https://npmmirror.com/mirrors/selenium/'
    $env:OPERADB_DOWNLOAD_HOST      = 'https://npmmirror.com/mirrors/operadb/'
    $env:PYTHON_MIRROR              = 'https://npmmirror.com/mirrors/python/'

    $proc = Start-Process -FilePath 'npm.cmd' -ArgumentList @(
        'install',
        '--no-audit',
        '--no-fund',
        '--include=dev'
    ) `
        -WorkingDirectory $LocalRoot -NoNewWindow -Wait -PassThru `
        -RedirectStandardOutput (Join-Path $LocalRoot 'npm-install.out.log') `
        -RedirectStandardError  (Join-Path $LocalRoot 'npm-install.err.log')
    if ($proc.ExitCode -ne 0) {
        Log "[FAIL] npm install exit=$($proc.ExitCode)" 'Red'
        Log "  See $LocalRoot\npm-install.err.log" 'Red'
        Log "Press Enter to close..." 'Yellow'
        Read-Host
        exit 1
    }
} else {
    Log "[OK] deps present (local node_modules)" 'Green'
}

# ---- 释放 8787 ----
$port = Get-NetTCPConnection -LocalPort 8787 -State Listen -ErrorAction SilentlyContinue
if ($port) {
    foreach ($c in $port) {
        Log "  killing pid=$($c.OwningProcess) on :8787" 'DarkGray'
        Stop-Process -Id $c.OwningProcess -Force -ErrorAction SilentlyContinue
    }
    Start-Sleep -Milliseconds 500
}

# ---- 注入仓库根环境变量 ----
# VM 本地副本只镜像 src/electron/server/scripts，没有 .vscode/scripts 和 csharp_sw，
# 因此 electron 进程的 resolveRepoRoot() 必须显式知道宿主仓库根在哪。
# Z:\ 是 SMB 共享，fs.existsSync 在 SMB 偶发掉线时会被 try/catch 当 false，
# 用环境变量传路径更可靠（electron 进程优先读 SW_REPO_ROOT）。
$env:SW_REPO_ROOT = 'Z:\'

# ---- 启动 ----
Log "==> npm run dev:desktop (local: $LocalRoot) [SW_REPO_ROOT=$env:SW_REPO_ROOT]" 'Green'
Set-Location $LocalRoot
try {
    npm run dev:desktop
}
finally {
    Log "" 'DarkGray'
    Log "(dev:desktop ended)" 'DarkGray'
}

Log "Press Enter to close..." 'Yellow'
Read-Host