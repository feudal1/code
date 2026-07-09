<#
.SYNOPSIS
整机修改工具 — 给定设计总长和中心距，计算并（可选）应用整机方程式

.DESCRIPTION
AI 可调用的整机修改工具。复刻 C# FixedBeamMountHole + PowerRollerLineEquationApplier 逻辑。

支持两种工作模式：
  calc  — 纯计算，不访问 SolidWorks（默认）
  apply — 通过桥接服务器(port 8789)将方程式写入 SolidWorks 零件
  full  — 先 calc 再 apply

计算内容：
  1. 固定梁 / 链条护板：实际长度 = n×中心距 + 调整量；离边 = 调整量÷2；孔数 = n+1
     · 11 齿调整范围 65–中心距；14 齿 75–中心距
  2. 拉杆方管：拉杆总长 = 设计总长 − (离边 + 中心距 + 81.25) × 2
  3. 链传动垂直距离（可选，传 -ChainLength 时计算）：
     h = sqrt(((L − a − Z×p) / 2)² − (a/2)²)
     L = 链条总长, a = 两上链轮水平中心距, Z = 齿数, p = 节距(12.7)

.PARAMETER Length
设计总长 (mm)，必填。如 974

.PARAMETER CenterDistance
链轮中心距/节距 (mm)，必填。如 82。
须 ≥ 75（14 齿最小调整量）

.PARAMETER Mode
calc  — 仅计算（默认）
apply — 仅应用到 SolidWorks（需 SW 运行 + 桥接服务器）
full  — 计算 + 应用

.PARAMETER ToothKey
齿型：11 或 14，默认 11

.PARAMETER PullRodEndMargin
拉杆端部余量 (mm)，默认 81.25

.PARAMETER AssemblyPath
装配体路径（apply 模式可选，默认当前活动装配体）

.PARAMETER BridgePort
桥接服务器端口，默认 8789

.PARAMETER ChainLength
链条总长 (mm)。传入时额外计算链传动底部链轮垂直距离 h

.PARAMETER HorizontalCenterDistance
两上链轮水平中心距 (mm)，默认 120。仅与 -ChainLength 配合使用

.PARAMETER Teeth
链轮齿数，默认 11。仅与 -ChainLength 配合使用

.PARAMETER Pitch
链条节距 (mm)，默认 12.7 (08B)。仅与 -ChainLength 配合使用

.EXAMPLE
.\modify_machine.ps1 -Length 974 -CenterDistance 82
# 计算 974mm 总长、82mm 中心距的整机参数

.EXAMPLE
.\modify_machine.ps1 -Length 974 -CenterDistance 82 -Mode apply
# 应用到 SolidWorks

.EXAMPLE
.\modify_machine.ps1 -Length 974 -CenterDistance 82 -Mode full
# 计算 + 应用

.EXAMPLE
.\modify_machine.ps1 -Length 974 -CenterDistance 82 -ChainLength 974 -HorizontalCenterDistance 82
# 额外计算链传动垂直距离

.NOTES
桥接服务器由 SolidWorks 插件 (sw_plugin) 启动，监听 localhost:8789。
环境变量 MY_C_SW_BRIDGE_HTTP_PORT 可覆盖端口。
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, HelpMessage = "设计总长 mm")]
    [double]$Length,

    [Parameter(Mandatory = $true, HelpMessage = "链轮中心距/节距 mm")]
    [double]$CenterDistance,

    [ValidateSet('calc', 'apply', 'full')]
    [string]$Mode = 'calc',

    [string]$ToothKey = '11',

    [double]$PullRodEndMargin = 81.25,

    [string]$AssemblyPath = '',

    [int]$BridgePort = 0,

    [double]$ChainLength = 0,

    [double]$HorizontalCenterDistance = 120,

    [int]$Teeth = 11,

    [double]$Pitch = 12.7,

    [string]$FixedBeamKeyword = ''
)

$ErrorActionPreference = 'Stop'

# ── 辅助函数 ──────────────────────────────────────────

function Format-Mm([double]$v) {
    if ([Math]::Abs($v - [Math]::Round($v)) -lt 1e-9) {
        return [string][Math]::Round($v)
    }
    return $v.ToString('0.###', [System.Globalization.CultureInfo]::InvariantCulture)
}

function Build-RangeText([double]$min, [double]$max) {
    return "$(Format-Mm $min)–$(Format-Mm $max)"
}

function Build-Formula([double]$cd, [int]$seg, [double]$adj, [double]$actual) {
    $pitchText = Format-Mm $cd
    $adjText   = Format-Mm $adj
    $lenText   = Format-Mm $actual
    if ([Math]::Abs($adj) -lt 1e-9) {
        return "${pitchText}×${seg}=${lenText}"
    }
    return "${pitchText}×${seg}+${adjText}=${lenText}"
}

# ── 固定梁计算（复刻 FixedBeamMountHole.CalculateForProfile） ──

function Calc-FixedBeam([double]$designLen, [double]$cd, [string]$key, [string]$label, [double]$minAdj) {
    $maxAdj = $cd  # 最大调整量 = 中心距

    $floorSeg = [int][Math]::Floor($designLen / $cd)
    if ($floorSeg -lt 1) { $floorSeg = 1 }

    $baseMm = $floorSeg * $cd
    $diff   = $designLen - $baseMm

    $seg      = 0
    $adj      = 0.0
    $reason   = ''

    if ($diff -ge ($minAdj - 1e-9) -and $diff -le ($maxAdj + 1e-9)) {
        $seg    = $floorSeg
        $adj    = $diff
        $reason = "差值 $(Format-Mm $diff) mm 在 ${label} 调整范围 $(Format-Mm $minAdj)–$(Format-Mm $maxAdj) mm 内"
    }
    elseif ($diff -lt ($minAdj - 1e-9)) {
        $candidateUp   = $baseMm + $minAdj
        $candidateDown = [double]::NaN
        if ($floorSeg -gt 1) {
            $candidateDown = ($floorSeg - 1) * $cd + $maxAdj
        }
        if ([double]::IsNaN($candidateDown) -or
            [Math]::Abs($designLen - $candidateUp) -le ([Math]::Abs($designLen - $candidateDown) + 1e-9)) {
            $seg    = $floorSeg
            $adj    = $minAdj
            $reason = "差值 $(Format-Mm $diff) mm 小于 ${label} 最小调整 $(Format-Mm $minAdj) mm，取 n×$(Format-Mm $cd)+最小调整"
        }
        else {
            $seg    = $floorSeg - 1
            $adj    = $maxAdj
            $reason = "差值 $(Format-Mm $diff) mm 小于 ${label} 最小调整 $(Format-Mm $minAdj) mm，取 (n-1)×$(Format-Mm $cd)+最大调整"
        }
    }
    else {
        $seg    = $floorSeg
        $adj    = $maxAdj
        $reason = "差值 $(Format-Mm $diff) mm 大于 ${label} 最大调整 $(Format-Mm $maxAdj) mm，取 n×$(Format-Mm $cd)+最大调整"
    }

    $actualLen  = $seg * $cd + $adj
    $edgeDist   = $adj / 2.0
    $formula    = Build-Formula $cd $seg $adj $actualLen
    $delta      = $actualLen - $designLen
    $adjRange   = Build-RangeText $minAdj $maxAdj
    $dsgRangeMin = $seg * $cd + $minAdj
    $dsgRangeMax = $seg * $cd + $maxAdj
    $dsgRange   = Build-RangeText $dsgRangeMin $dsgRangeMax
    $holeCount  = $seg + 1

    return [ordered]@{
        toothKey           = $key
        toothLabel         = $label
        minAdjustmentMm    = [Math]::Round($minAdj, 3)
        maxAdjustmentMm    = [Math]::Round($maxAdj, 3)
        adjustmentRangeText = $adjRange
        designRangeMinMm   = [Math]::Round($dsgRangeMin, 3)
        designRangeMaxMm   = [Math]::Round($dsgRangeMax, 3)
        designRangeText    = $dsgRange
        segmentCount       = $seg
        holeCount          = $holeCount
        adjustmentMm       = [Math]::Round($adj, 3)
        actualLengthMm     = [Math]::Round($actualLen, 3)
        edgeDistanceMm     = [Math]::Round($edgeDist, 3)
        formula            = $formula
        deltaFromDesignMm  = [Math]::Round($delta, 3)
        reason             = $reason
    }
}

# ── 链传动垂直距离计算 ─────────────────────────────────

function Calc-ChainVertical([double]$chainLen, [double]$horizCd, [int]$teeth, [double]$pitch) {
    $arcConst = $teeth * $pitch
    $halfA    = $horizCd / 2.0
    $remainder = $chainLen - $horizCd - $arcConst

    if ($remainder -le 0) {
        return [ordered]@{
            success          = $false
            error            = "链条总长 $chainLen 不足：L − a − Z×p = $remainder ≤ 0"
            chainLengthMm    = $chainLen
            horizontalCenterDistanceMm = $horizCd
            arcLengthMm      = $arcConst
        }
    }

    $diag = $remainder / 2.0
    $hSq  = $diag * $diag - $halfA * $halfA

    if ($hSq -le 0) {
        return [ordered]@{
            success          = $false
            error            = "斜边 $diag 不足覆盖半中心距 $halfA，h² = $hSq ≤ 0"
            chainLengthMm    = $chainLen
            horizontalCenterDistanceMm = $horizCd
            arcLengthMm      = $arcConst
            diagonalMm       = [Math]::Round($diag, 3)
        }
    }

    $h = [Math]::Sqrt($hSq)
    $calcLen = $horizCd + 2 * $diag + $arcConst
    $err = [Math]::Abs($calcLen - $chainLen)

    # 节数
    $requiredLinks = $chainLen / $pitch
    $actualLinks = [Math]::Round($requiredLinks)

    return [ordered]@{
        success                   = $true
        chainLengthMm             = [Math]::Round($chainLen, 2)
        horizontalCenterDistanceMm = $horizCd
        teeth                     = $teeth
        pitchMm                   = $pitch
        arcLengthMm               = [Math]::Round($arcConst, 2)
        diagonalMm                = [Math]::Round($diag, 3)
        verticalDistanceMm        = [Math]::Round($h, 3)
        calculatedLengthMm        = [Math]::Round($calcLen, 2)
        errorMm                   = [Math]::Round($err, 3)
        requiredLinks             = [Math]::Round($requiredLinks, 2)
        actualLinks               = $actualLinks
        model                     = "L = a + 2*diag + Z*p"
    }
}

# ── 桥接服务器调用 ─────────────────────────────────────

function Get-BridgePort {
    if ($BridgePort -gt 0) { return $BridgePort }
    $envPort = $env:MY_C_SW_BRIDGE_HTTP_PORT
    if ($envPort -and [int]::TryParse($envPort.Trim(), [ref]$null)) { return [int]$envPort }
    return 8789
}

function Send-Bridge([string]$action, $bridgeArgs) {
    $port = Get-BridgePort
    $url = "http://localhost:${port}/api/sw-command-bridge"

    # 把参数铺平到 JSON 顶层（BridgeRequest 的 keyword/partName/designLengthMm 等都是顶层属性）
    $bodyObj = [ordered]@{ action = $action }
    foreach ($k in $bridgeArgs.Keys) {
        $bodyObj[$k] = $bridgeArgs[$k]
    }
    $bodyJson = $bodyObj | ConvertTo-Json -Depth 10
    $bodyBytes = [System.Text.Encoding]::UTF8.GetBytes($bodyJson)

    try {
        $resp = Invoke-RestMethod -Uri $url -Method Post -ContentType 'application/json; charset=utf-8' -Body $bodyBytes -TimeoutSec 120
        return $resp
    }
    catch {
        return [ordered]@{
            success = $false
            message = "桥接服务器调用失败: $($_.Exception.Message)"
            bridgeUrl = $url
        }
    }
}

# ── 主逻辑 ─────────────────────────────────────────────

# 参数校验
if ($CenterDistance -lt 75) {
    $minRequired = 75  # max(65, 75) = 75
    Write-Error "centerDistanceMm 须 >= $minRequired mm（14 齿最小调整量 75 mm）"
    exit 1
}

# 齿型定义
$profiles = @(
    @{ Key = '11'; Label = '11齿'; MinAdj = 65 },
    @{ Key = '14'; Label = '14齿'; MinAdj = 75 }
)

# ── 1. 计算固定梁 ──
$beamResults = @()
foreach ($p in $profiles) {
    $beamResults += , (Calc-FixedBeam $Length $CenterDistance $p.Key $p.Label $p.MinAdj)
}

# 选中目标齿型
$selectedBeam = $beamResults | Where-Object { $_.toothKey -eq $ToothKey }
if (-not $selectedBeam) {
    $selectedBeam = $beamResults[0]
    $ToothKey = $selectedBeam.toothKey
}

# ── 2. 计算拉杆 ──
$edgeDist     = $selectedBeam.edgeDistanceMm
$endDeduction = ($edgeDist + $CenterDistance + $PullRodEndMargin) * 2
$pullRodLen   = $Length - $endDeduction

$pullRod = [ordered]@{
    designLengthMm       = $Length
    centerDistanceMm     = $CenterDistance
    edgeDistanceMm       = [Math]::Round($edgeDist, 3)
    pullRodEndMarginMm   = $PullRodEndMargin
    endDeductionMm       = [Math]::Round($endDeduction, 3)
    pullRodLengthMm      = [Math]::Round($pullRodLen, 3)
    deductionFormula     = "($(Format-Mm $edgeDist)+$(Format-Mm $CenterDistance)+$(Format-Mm $PullRodEndMargin))×2=$(Format-Mm $endDeduction)"
}

# ── 3. 链传动垂直距离（可选）──
$chainResult = $null
if ($ChainLength -gt 0) {
    $chainResult = Calc-ChainVertical $ChainLength $HorizontalCenterDistance $Teeth $Pitch
}

# ── 4. 组装计算结果 ──
$calcOutput = [ordered]@{
    success       = $true
    mode          = $Mode
    message       = "整机计算完成：设计总长 $(Format-Mm $Length) mm，中心距 $(Format-Mm $CenterDistance) mm"
    parameters    = [ordered]@{
        designLengthMm     = $Length
        centerDistanceMm   = $CenterDistance
        toothKey           = $ToothKey
        pullRodEndMarginMm = $PullRodEndMargin
    }
    fixedBeam     = [ordered]@{
        selected  = $selectedBeam
        allTeeth  = $beamResults
    }
    pullRod       = $pullRod
    chainTransmission = $chainResult
}

# ── 5. 输出计算结果 ──
$calcJson = $calcOutput | ConvertTo-Json -Depth 10

if ($Mode -eq 'calc') {
    # 纯计算模式：直接输出
    $calcJson
    return
}

# full 模式：先输出计算结果
if ($Mode -eq 'full') {
    $calcJson
    Write-Host ''
    Write-Host '--- Applying to SolidWorks ---'
}

# ── 6. 应用到 SolidWorks ──
# 6a. 确保装配体已打开（如果当前活动文档不是装配体，尝试自动打开）
$resolvedAsmPath = $AssemblyPath
if (-not $resolvedAsmPath) {
    # 查询当前活动文档路径，推导装配体所在目录
    $docResp = Send-Bridge 'get_active_document_path' @{}
    if ($docResp.success -and $docResp.activeDocumentPath) {
        $activePath = $docResp.activeDocumentPath
        $dir = [System.IO.Path]::GetDirectoryName($activePath)
        # 在同目录下找 .SLDASM 文件（排除 ~$ 临时文件）
        $asmFiles = [System.IO.Directory]::GetFiles($dir, '*.SLDASM', [System.IO.SearchOption]::TopDirectoryOnly) |
            Where-Object { -not ([System.IO.Path]::GetFileName($_) -like '~$*') }
        # 优先匹配含“动力输送”或“MD-GTX”的装配体
        $preferred = $asmFiles | Where-Object {
            $name = [System.IO.Path]::GetFileName($_)
            $name -like '*MD-GTX*' -or $name -like '*动力输送*'
        } | Select-Object -First 1
        if ($preferred) {
            $resolvedAsmPath = $preferred
        } elseif ($asmFiles.Count -eq 1) {
            $resolvedAsmPath = $asmFiles[0]
        }
    }
}

if ($resolvedAsmPath) {
    $openArgs = [ordered]@{ documentPath = $resolvedAsmPath }
    $openResp = Send-Bridge 'open_document' $openArgs
    if (-not $openResp.success) {
        $openFailed = [ordered]@{
            success = $false
            message = "打开装配体失败: $($openResp.message)"
            mode    = 'apply'
            assemblyPath = $resolvedAsmPath
        }
        $openFailed | ConvertTo-Json -Depth 10
        return
    }
}

$applyArgs = [ordered]@{
    designLengthMm   = $Length
    centerDistanceMm = $CenterDistance
    toothKey         = $ToothKey
    pullRodEndMarginMm = $PullRodEndMargin
}
if ($resolvedAsmPath) {
    $applyArgs.assemblyPath = $resolvedAsmPath
}

$applyResult = Send-Bridge 'apply_power_roller_line_equations' $applyArgs

# -- 7. 固定梁补调（处理多零件同名情况）--
$fixedBeamRetry = $null

$fbFailed = $false
$fbErrorMsg = ''
if ($applyResult.powerRollerLinePartRows) {
    $fbRow = $applyResult.powerRollerLinePartRows | Where-Object { $_.role -eq 'fixedBeam' }
    if ($fbRow -and -not $fbRow.success) {
        $fbFailed = $true
        $fbErrorMsg = $fbRow.message
    }
}

if ($fbFailed) {
    # 策略：自动扫描装配体目录下含“梁”字的 .SLDPRT 文件，
    # 检查每个零件的方程式，找到含“总长/离边/孔数/中心距”的零件直接用 documentPath 调用
    $retryResults = @()
    $candidates = @()

    # 从 -FixedBeamKeyword 参数获取候选名
    if ($FixedBeamKeyword) {
        $keywordsToTry = $FixedBeamKeyword -split '[,;]' | ForEach-Object { $_.Trim() } | Where-Object { $_ }
        foreach ($kw in $keywordsToTry) {
            $candidates += [PSCustomObject]@{ keyword = $kw; source = 'param' }
        }
    }

    # 自动扫描目录补充候选（避免中文命令行编码问题）
    if ($resolvedAsmPath) {
        $asmDir = [System.IO.Path]::GetDirectoryName($resolvedAsmPath)
        $fixedBeamStr = ([char]0x56FA).ToString() + ([char]0x5B9A).ToString() + ([char]0x6881).ToString()  # 固定梁
        $allPrts = [System.IO.Directory]::GetFiles($asmDir, '*.SLDPRT', [System.IO.SearchOption]::TopDirectoryOnly)
        foreach ($p in $allPrts) {
            $name = [System.IO.Path]::GetFileName($p)
            if ($name.StartsWith('~$')) { continue }
            if ($name.Contains($fixedBeamStr)) {
                # 避免重复
                $already = $false
                foreach ($c in $candidates) {
                    if ($name -like "*$($c.keyword)*") { $already = $true; break }
                }
                if (-not $already) {
                    $candidates += [PSCustomObject]@{ keyword = $name; source = 'auto'; fullPath = $p }
                }
            }
        }
    }

    foreach ($c in $candidates) {
        # 确定完整路径
        $partPath = $c.fullPath
        if (-not $partPath -and $resolvedAsmPath) {
            $asmDir2 = [System.IO.Path]::GetDirectoryName($resolvedAsmPath)
            $partPath = [System.IO.Path]::Combine($asmDir2, "$($c.keyword).SLDPRT")
        }

        if ($partPath -and [System.IO.File]::Exists($partPath)) {
            # 直接用 documentPath 调用，绕过装配体搜索
            $fbArgs = [ordered]@{
                designLengthMm   = $Length
                centerDistanceMm = $CenterDistance
                toothKey         = $ToothKey
                documentPath     = $partPath
            }
            if ($resolvedAsmPath) { $fbArgs.assemblyPath = $resolvedAsmPath }

            $fbResp = Send-Bridge 'apply_fixed_beam_equations' $fbArgs
            $retryResults += [PSCustomObject]@{
                keyword   = $c.keyword
                source    = $c.source
                success   = $fbResp.success
                message   = $fbResp.message
                partName  = $fbResp.resolvedPartName
                partPath  = $fbResp.resolvedPartPath
                equationUpdates = $fbResp.fixedBeamEquationUpdates
            }
        }
    }

    if ($retryResults.Count -gt 0) {
        $fixedBeamRetry = [ordered]@{
            triggered = $true
            reason    = $fbErrorMsg
            candidates = ($candidates | ForEach-Object { $_.keyword })
            results   = $retryResults
        }
    }
    else {
        $fixedBeamRetry = [ordered]@{
            triggered = $false
            reason    = $fbErrorMsg
            hint      = '未找到含“梁”字的 .SLDPRT 文件，或文件不存在'
        }
    }
}

# ── 8. 清理：关闭打开的零件，保留装配体 ──
$partsToClose = @()

# 从 powerRollerLine 结果收集打开的零件路径
if ($applyResult.powerRollerLinePartRows) {
    foreach ($row in $applyResult.powerRollerLinePartRows) {
        if ($row.partPath -and $row.partPath -ne $resolvedAsmPath) {
            $partsToClose += $row.partPath
        }
    }
}

# 从固定梁补调结果收集打开的零件路径
if ($fixedBeamRetry -and $fixedBeamRetry.results) {
    foreach ($r in $fixedBeamRetry.results) {
        if ($r.partPath -and $r.partPath -ne $resolvedAsmPath) {
            $partsToClose += $r.partPath
        }
    }
}

$partsToClose = $partsToClose | Sort-Object -Unique
if ($partsToClose.Count -gt 0) {
    $closeArgs = [ordered]@{ documentPaths = $partsToClose }
    $closeResp = Send-Bridge 'close_documents' $closeArgs
}

# 重新激活装配体（确保 SolidWorks 焦点在装配体上）
if ($resolvedAsmPath) {
    $reactivateArgs = [ordered]@{ documentPath = $resolvedAsmPath }
    Send-Bridge 'open_document' $reactivateArgs | Out-Null
}

$applyOutput = [ordered]@{
    success  = $applyResult.success
    message  = $applyResult.message
    mode     = 'apply'
    bridgeResponse = $applyResult
}
if ($fixedBeamRetry) {
    $applyOutput.fixedBeamRetry = $fixedBeamRetry
}
if ($partsToClose.Count -gt 0) {
    $applyOutput.closedDocuments = $partsToClose
    $applyOutput.closeResult = $closeResp
}

$applyOutput | ConvertTo-Json -Depth 10
