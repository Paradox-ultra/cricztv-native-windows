$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$InputApk = Join-Path $Root "input\base.apk"
$Analysis = Join-Path $Root "analysis"
$Decoded = Join-Path $Analysis "decoded"
$JadxOut = Join-Path $Analysis "jadx"
if (!(Test-Path $InputApk)) { throw "Place the supplied APK at $InputApk" }
New-Item -ItemType Directory -Force -Path $Analysis | Out-Null
$Apktool = $env:APKTOOL_JAR
$Jadx = $env:JADX_BIN
if (!$Apktool -or !(Test-Path $Apktool)) { throw "Set APKTOOL_JAR to apktool_*.jar from https://github.com/iBotPeaches/Apktool/releases" }
if (!$Jadx -or !(Test-Path $Jadx)) { throw "Set JADX_BIN to jadx.bat from https://github.com/skylot/jadx/releases" }
if (!(Get-Command java -ErrorAction SilentlyContinue)) { throw "Java is required to run Apktool." }
java -jar $Apktool d -f $InputApk -o $Decoded
& $Jadx -d $JadxOut $InputApk
Write-Host "Decoded resources: $Decoded"
Write-Host "Decompiled source: $JadxOut"
