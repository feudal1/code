param(
    [switch]$SummaryOnly,
    [string]$TemplateId = "",
    [int]$TimeoutSec = 900,
    [string]$Uri = "http://127.0.0.1:8789"
)

$ErrorActionPreference = 'Stop'
try {
    chcp 65001 | Out-Null
    [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
    $OutputEncoding = [Console]::OutputEncoding
} catch {}

$bodyObj = @{ action = "sample_assembly_mate_point_cloud_preview" }
if ($SummaryOnly) { $bodyObj.summaryOnly = $true }
if ($TemplateId.Trim()) { $bodyObj.templateId = $TemplateId.Trim() }
$json = $bodyObj | ConvertTo-Json -Compress

Write-Host "POST $Uri $json"
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$res = Invoke-RestMethod `
    -Uri $Uri `
    -Method POST `
    -ContentType "application/json; charset=utf-8" `
    -Body ([Text.Encoding]::UTF8.GetBytes($json)) `
    -TimeoutSec $TimeoutSec
$sw.Stop()

Write-Host ("elapsedSec={0:N1} success={1}" -f $sw.Elapsed.TotalSeconds, $res.success)
Write-Host "message=$($res.message)"
if ($res.assemblyPath) { Write-Host "assemblyPath=$($res.assemblyPath)" }

$clouds = @()
if ($res.assemblyComponentPointClouds) { $clouds = @($res.assemblyComponentPointClouds) }
Write-Host "componentCount=$($clouds.Count)"
foreach ($c in ($clouds | Sort-Object {
    if ($_.pointCount) { -$_.pointCount }
    elseif ($_.points) { -@($_.points).Count }
    else { 0 }
})) {
    $n = if ($null -ne $c.pointCount -and "$($c.pointCount)" -ne "") { [int]$c.pointCount } else { @($c.points).Count }
    Write-Host ("{0,-8} ann={1} topo={2} cat={3}  {4}" -f $n, $c.isAnnotated, $c.topologyRegistered, $c.partCategoryType, $c.componentName)
}
