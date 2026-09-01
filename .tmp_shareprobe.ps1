# Corrected SMB2 header (64 bytes, includes TreeId) + negotiate; then probe printer share names
$smb2 = New-Object System.Collections.Generic.List[byte]
[void]$smb2.AddRange([byte[]](0xFE,0x53,0x4D,0x42))    # ProtocolId
[void]$smb2.AddRange([byte[]](0x40,0x00))               # StructureSize 64
[void]$smb2.AddRange([byte[]](0x00,0x00))               # CreditCharge
[void]$smb2.AddRange([byte[]](0x00,0x00,0x00,0x00))     # Status
[void]$smb2.AddRange([byte[]](0x00,0x00))               # Command = NEGOTIATE
[void]$smb2.AddRange([byte[]](0x01,0x00))               # Credits
[void]$smb2.AddRange([byte[]](0x00,0x00,0x00,0x00))     # Flags
[void]$smb2.AddRange([byte[]](0x00,0x00,0x00,0x00))     # NextCommand
[void]$smb2.AddRange([byte[]](0x01,0x00,0x00,0x00,0x00,0x00,0x00,0x00)) # MessageId
[void]$smb2.AddRange([byte[]](0xFF,0xFE,0x00,0x00))     # ProcessId/Reserved
[void]$smb2.AddRange([byte[]](0x00,0x00,0x00,0x00))     # TreeId  <- was missing before
[void]$smb2.AddRange([byte[]](0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00)) # SessionId
[void]$smb2.AddRange([byte[]](0x00)*16)                 # Signature
[void]$smb2.AddRange([byte[]](0x24,0x00))               # StructureSize 36
[void]$smb2.AddRange([byte[]](0x02,0x00))               # DialectCount
[void]$smb2.AddRange([byte[]](0x01,0x00))               # SecurityMode
[void]$smb2.AddRange([byte[]](0x00,0x00))               # Reserved
[void]$smb2.AddRange([byte[]](0x01,0x00,0x00,0x00))     # Capabilities
[void]$smb2.AddRange([Guid]::NewGuid().ToByteArray())   # ClientGuid
[void]$smb2.AddRange([byte[]](0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00)) # CtxOffset/Cnt + Resv
[void]$smb2.AddRange([byte[]](0x02,0x02,0x00,0x03))     # Dialects 2.0.2, 3.0

$len = [int]$smb2.Count - 4   # NetBIOS length excludes the 4-byte header
$pkt = New-Object System.Collections.Generic.List[byte]
[void]$pkt.AddRange([byte[]](0x00))
[void]$pkt.AddRange([byte[]]([int][Math]::Floor($len / 65536), [int][Math]::Floor(($len % 65536) / 256), [int]($len % 256)))
[void]$pkt.AddRange($smb2)

$client = New-Object Net.Sockets.TcpClient
$client.Connect('192.168.1.4', 445)
$stream = $client.GetStream()
$data = $pkt.ToArray()
$stream.Write($data, 0, $data.Length)
$stream.ReadTimeout = 4000
$buf = New-Object byte[] 128
try { $n = $stream.Read($buf, 0, $buf.Length) } catch { $n = 0 }
$client.Close()
Write-Host "SMB2 negotiate (fixed packet) response bytes: $n"
if ($n -ge 68) {
  Write-Host ("selected dialect = 0x" + ('{0:X4}' -f ($buf[70] + 256 * $buf[71])))
}

# Probe likely printer share names: 67=not exist, 1326=exists but auth needed, 0=connected
foreach ($s in 'BrotherHL2260D','BrotherHL-2260D','Brother HL-2260D','brother','HLL2260D','printer') {
  $null = & net.exe use ("\\192.168.1.4\" + $s) 2>&1
  $code = $LASTEXITCODE
  Write-Host ("share '" + $s + "' -> net use exit " + $code)
}
& net.exe use * /delete /y 2>&1 | Out-Null
