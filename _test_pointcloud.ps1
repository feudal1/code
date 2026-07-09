$sw = [System.Diagnostics.Stopwatch]::StartNew()
try {
    $res = Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:8789/" `
        -ContentType "application/json" `
        -Body '{"action":"sample_assembly_mate_point_cloud_preview","templateId":"default"}' `
        -TimeoutSec 600
    $sw.Stop()
    Write-Host "elapsed=$($sw.ElapsedMilliseconds)ms success=$($res.success)"
    if ($res.data) {
        Write-Host "components=$($res.data.Count)"
        foreach ($c in $res.data) {
            Write-Host "  $($c.ComponentName): pts=$($c.Points.Count) relevant=$($c.IsAnnotated)"
        }
    }
    if ($res.message) { Write-Host "message=$($res.message)" }
} catch {
    $sw.Stop()
    Write-Host "elapsed=$($sw.ElapsedMilliseconds)ms ERROR: $($_.Exception.Message)"
}
