$body = '{"action":"apply_fixed_beam_equations","arguments":{"designLengthMm":3030,"centerDistanceMm":120,"keyword":"链条护板"}}'
$bytes = [System.Text.Encoding]::UTF8.GetBytes($body)
$resp = Invoke-RestMethod -Uri 'http://127.0.0.1:8789/api/sw-command-bridge' -Method POST -ContentType 'application/json; charset=utf-8' -Body $bytes
$resp | ConvertTo-Json -Depth 10
