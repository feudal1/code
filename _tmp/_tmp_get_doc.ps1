$body = '{"action":"get_active_document_path","arguments":{}}'
$bytes = [System.Text.Encoding]::UTF8.GetBytes($body)
$resp = Invoke-RestMethod -Uri 'http://127.0.0.1:8789/api/sw-command-bridge' -Method POST -ContentType 'application/json; charset=utf-8' -Body $bytes
$resp | ConvertTo-Json -Depth 10
