# TVPlay 离线构建：javac → d8 → aapt2 link → 塞 dex → zipalign → apksigner
# 产物 tvplay.apk；签名 tvplay.keystore（gitignored，备份在 E:\my_data\tvplayer-sign\）
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

$SDK   = "$env:LOCALAPPDATA\Android\Sdk"
$BT    = "$SDK\build-tools\36.0.0"
$AJAR  = "$SDK\platforms\android-36\android.jar"
$JAVAC = "E:\tools\jdk-21\bin\javac.exe"
$JAR   = "E:\tools\jdk-21\bin\jar.exe"
$KS    = "$root\tvplay.keystore"

if (-not (Test-Path $KS)) {
    & "E:\tools\jdk-21\bin\keytool.exe" -genkeypair -alias tv -keyalg RSA -keysize 2048 -validity 10000 `
        -keystore $KS -storepass tvplay123 -keypass tvplay123 -dname "CN=TVPlay" | Out-Null
    Write-Host "生成新签名 $KS（记得同步备份到 E:\my_data\tvplayer-sign\）"
}

if (Test-Path out) { Remove-Item -Recurse -Force out }
New-Item -ItemType Directory -Force out\classes, out\dex | Out-Null

Write-Host "[1/5] javac"
& $JAVAC -encoding UTF-8 -source 8 -target 8 -bootclasspath $AJAR -d out\classes (Get-ChildItem -Recurse src -Filter *.java | ForEach-Object FullName)
if ($LASTEXITCODE) { throw "javac failed" }

Write-Host "[2/5] d8"
& "$BT\d8.bat" --min-api 22 --output out\dex (Get-ChildItem -Recurse out\classes -Filter *.class | ForEach-Object FullName)
if ($LASTEXITCODE) { throw "d8 failed" }

Write-Host "[3/5] aapt2 link"
& "$BT\aapt2.exe" link -o out\tvplay-base.apk -I $AJAR --manifest AndroidManifest.xml
if ($LASTEXITCODE) { throw "aapt2 failed" }

Write-Host "[4/5] dex 入包 + zipalign"
& $JAR uf out\tvplay-base.apk -C out\dex classes.dex
& "$BT\zipalign.exe" -f 4 out\tvplay-base.apk out\tvplay-aligned.apk
if ($LASTEXITCODE) { throw "zipalign failed" }

Write-Host "[5/5] 签名"
& "$BT\apksigner.bat" sign --ks $KS --ks-pass pass:tvplay123 --key-pass pass:tvplay123 --out tvplay.apk out\tvplay-aligned.apk
if ($LASTEXITCODE) { throw "sign failed" }

Write-Host "完成：$root\tvplay.apk"
