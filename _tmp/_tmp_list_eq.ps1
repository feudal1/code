$body = '{"action":"list_part_equations","arguments":{"documentPath":"E:\\cqh-图纸\\流水线-汇总\\滚筒线\\滚筒800x3030\\滚筒800x3030x750\\台面\\L2474x120链条护板.SLDPRT"}}'
$bytes = [System.Text.Encoding]::UTF8.GetBytes($body)
$resp = Invoke-RestMethod -Uri 'http://127.0.0.1:8789/api/sw-command-bridge' -Method POST -ContentType 'application/json; charset=utf-8' -Body $bytes
$resp | ConvertTo-Json -Depth 10
