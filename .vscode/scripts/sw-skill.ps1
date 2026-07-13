# sw-skill.ps1 — SW plugin skill gateway (independent of Cursor rules)
#
# Usage:
#   sw-skill actions                       # list bridge actions (with descriptions)
#   sw-skill actions --keyword chain       # filter
#   sw-skill scripts                       # scan calc_*.py / explain_*.py in repo
#   sw-skill scripts --keyword chain       # filter
#   sw-skill ask "calc motor vertical distance"  # NL routing -> bridge action or python script
#   sw-skill routes                        # print full routing table
#   sw-skill ping                          # check if SW bridge is alive
#
# Works in any PowerShell environment — no Cursor/VS Code/Agent rule required.
# Bridge calls go through sw-bridge-request.ps1 (handles UTF-8 properly).
# Routing table is decoupled in sw-skill-router.json — any Agent can read this JSON directly.

[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('actions', 'scripts', 'ask', 'routes', 'ping')]
    [string]$Command = 'routes',

    [Parameter(Position = 1)]
    [string]$Query = '',

    [string]$Keyword = '',

    [string]$BridgeUri = 'http://127.0.0.1:8789',

    [string]$RouterPath = ''
)

# RouterPath 默认值在参数默认值里写 $PSScriptRoot 在某些 PS5 上下文失效
if ([string]::IsNullOrEmpty($RouterPath)) {
    $RouterPath = Join-Path $PSScriptRoot 'sw-skill-router.json'
}

$ErrorActionPreference = 'Stop'

# 工具函数：UTF-8 控制台输出（中文不乱码）
function Write-SkillUtf8 {
    try {
        chcp 65001 | Out-Null
        [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
        $OutputEncoding = [Console]::OutputEncoding
    } catch {}
}

# 工具函数：调用桥
function Invoke-SkillBridge {
    param([string]$Body)
    $bridgeScript = Join-Path $PSScriptRoot 'sw-bridge-request.ps1'
    if (-not (Test-Path $bridgeScript)) {
        return $null
    }
    try {
        $out = & $bridgeScript -JsonBody $Body -Uri $BridgeUri 2>&1
        return ($out | Out-String)
    } catch {
        return $null
    }
}

# 工具函数：读路由表
function Get-SkillRouter {
    if (-not (Test-Path $RouterPath)) {
        Write-Warning "路由表未找到: $RouterPath"
        return $null
    }
    try {
        return Get-Content -Raw -Path $RouterPath -Encoding UTF8 | ConvertFrom-Json
    } catch {
        Write-Warning "路由表解析失败: $_"
        return $null
    }
}

# 工具函数：仓库根（从脚本路径反推 2 层）
$Script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path

function Find-SkillScripts {
    param([string]$KeywordFilter = '')
    $patterns = @(
        'csharp_sw\share\tools\calc_*.py',
        'csharp_sw\share\tools\explain_*.py',
        'csharp_sw\share\tools\test_chain_*.py'
    )
    $results = @()
    foreach ($pat in $patterns) {
        $full = Join-Path $Script:RepoRoot $pat
        Get-ChildItem -Path $full -ErrorAction SilentlyContinue | ForEach-Object {
            $rel = $_.FullName.Substring($Script:RepoRoot.Length).TrimStart('\', '/')
            if ([string]::IsNullOrEmpty($KeywordFilter) -or
                $_.Name.IndexOf($KeywordFilter, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
                $results += [PSCustomObject]@{
                    Name = $_.Name
                    Path = $rel
                    Size = $_.Length
                }
            }
        }
    }
    return $results
}

# === 主流程 ===
Write-SkillUtf8

switch ($Command) {
    'ping' {
        $r = Invoke-SkillBridge '{"action":"ping"}'
        if ($r) {
            Write-Host "[bridge ping] $r"
        } else {
            Write-Host "[bridge ping] FAIL — 桥未启动或不可达 ($BridgeUri)"
            exit 1
        }
    }

    'actions' {
        $body = '{"action":"list_actions"}'
        $r = Invoke-SkillBridge $body
        if (-not $r) {
            Write-Host "FAIL — 无法调用桥 ($BridgeUri)。先确认 SolidWorks 已开 + 插件已加载。"
            exit 1
        }
        if ($Keyword) {
            # 简单过滤：行内含关键词
            $r | Select-String -Pattern $Keyword -SimpleMatch | ForEach-Object { Write-Host $_.Line }
        } else {
            Write-Host $r
        }
    }

    'scripts' {
        $list = Find-SkillScripts -KeywordFilter $Keyword
        if ($list.Count -eq 0) {
            Write-Host "(无匹配脚本)"
        } else {
            $list | Format-Table -AutoSize | Out-String | Write-Host
            [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            Write-Host ("Found " + $list.Count + " scripts")
        }
    }

    'routes' {
        $router = Get-SkillRouter
        if (-not $router) { exit 1 }
        Write-Host ("=== SW Skill Router v" + $router.version + "  (" + (Get-Date -Format 'yyyy-MM-dd') + ") ===")
        Write-Host ""
        foreach ($r in $router.router) {
            $line = "[" + $r.id + "]  " + $r.kind
            if ($r.kind -eq 'bridge_action') {
                $line += "  ->  action=" + $r.action
            } elseif ($r.kind -eq 'python_script') {
                $line += "  ->  path=" + $r.path
            }
            Write-Host $line -ForegroundColor Cyan
            $kwCn = ($r.query_keywords_cn -join ' / ')
            $kwEn = ($r.query_keywords_en -join ' / ')
            Write-Host "    Keywords (CN): $kwCn"
            if ($kwEn) { Write-Host "    Keywords (EN):          $kwEn" }
            if ($r.needs_sw_open) { Write-Host "    [REQUIRES] SW open" -ForegroundColor Yellow }
            Write-Host ""
        }
        Write-Host "Examples:"
        Write-Host "  sw-skill ask 'calc motor vertical distance'"
        Write-Host "  \$env:SW_SKILL_QUERY='chain links 44'; sw-skill ask"
        Write-Host "  sw-skill actions --keyword chain"
        Write-Host "  sw-skill scripts --keyword chain"
    }

    'ask' {
        # 如果命令行 Query 为空（PS5 中文参数易解析失败），从环境变量读取
        if ([string]::IsNullOrWhiteSpace($Query)) {
            $Query = $env:SW_SKILL_QUERY
        }
        if ([string]::IsNullOrWhiteSpace($Query)) {
            Write-Host "Usage: sw-skill ask '<natural language query>'"
            Write-Host "   or: \$env:SW_SKILL_QUERY='...'; sw-skill ask"
            Write-Host "Example: sw-skill ask 'calc motor vertical distance'"
            exit 1
        }
        $router = Get-SkillRouter
        if (-not $router) { exit 1 }

        $q = $Query.ToLowerInvariant()
        $matches = @()
        foreach ($r in $router.router) {
            $score = 0
            foreach ($kw in $r.query_keywords_cn) {
                if ($q.IndexOf($kw.ToLowerInvariant()) -ge 0) { $score += 2 }
            }
            foreach ($kw in $r.query_keywords_en) {
                if ($q.IndexOf($kw.ToLowerInvariant()) -ge 0) { $score += 1 }
            }
            if ($score -gt 0) {
                $matches += [PSCustomObject]@{
                    Score = $score
                    Route = $r
                }
            }
        }
        $matches = $matches | Sort-Object -Property Score -Descending

        if ($matches.Count -eq 0) {
            Write-Host "No skill matched. Try more specific keywords (e.g. 'chain link', 'paint', 'fixed beam', 'thickness deduction')."
            Write-Host "List all: sw-skill routes"
            exit 1
        }

        Write-Host "Query: $Query"
        Write-Host ("Matched " + $matches.Count.ToString() + " skills (by relevance):")
        Write-Host ""
        foreach ($m in $matches) {
            $r = $m.Route
            Write-Host ("  > [" + $r.id + "]  (score=" + $m.Score + ")") -ForegroundColor Green
            if ($r.kind -eq 'bridge_action') {
                Write-Host "    kind:   bridge action"
                Write-Host "    call:   action=$($r.action)"
                Write-Host "    args:   $($r.arguments_template | ConvertTo-Json -Compress)"
                if ($r.bridge_doc) { Write-Host "    doc:    $($r.bridge_doc)" }
            } elseif ($r.kind -eq 'python_script') {
                Write-Host "    kind:   Python script"
                Write-Host "    path:   $($r.path)"
                Write-Host "    params: $($r.params_defaults | ConvertTo-Json -Compress)"
                if ($r.model) { Write-Host "    model:  $($r.model)" }
            }
            if ($r.needs_sw_open) {
                Write-Host "    [REQUIRES] SW open" -ForegroundColor Yellow
            }
            Write-Host ""
        }

        # 顶部命中直接给一行可执行命令
        $top = $matches[0].Route
        Write-Host ("=" * 60) -ForegroundColor DarkGray
        if ($top.kind -eq 'bridge_action') {
            $argsJson = $top.arguments_template | ConvertTo-Json -Compress
            Write-Host "Direct invoke (replace placeholders):"
            Write-Host "  sw-skill actions  -> forward to bridge"
            Write-Host "  or directly:"
            Write-Host "    & '$PSScriptRoot\sw-bridge-request.ps1' '{\"action\":\"$($top.action)\",\"arguments\":$argsJson}'"
        } elseif ($top.kind -eq 'python_script') {
            Write-Host "Direct invoke:"
            Write-Host "  python '$Script:RepoRoot\$($top.path)'"
        }
    }
}

exit 0