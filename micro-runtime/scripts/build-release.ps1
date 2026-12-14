param(
    [string]$Version = "8.1.0",
    [string]$AndroidSdkDir = "$env:LOCALAPPDATA\Android\Sdk",
    [string]$ScrcpyDir = "",
    [switch]$CopyToEDrive
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path "$PSScriptRoot\..\..").Path
$distDir = Join-Path $repoRoot "dist"
$stageDir = Join-Path $distDir "stage"
$payload7z = Join-Path $distDir "payload.7z"
$setupOut = Join-Path $distDir "CricZTV-MicroRuntime-$Version-win-x64-Setup.exe"
$sevenZip = "C:\Program Files\7-Zip\7z.exe"

if (-not (Test-Path $sevenZip)) {
    throw "7-Zip not found at $sevenZip. Required for LZMA2 installer compression."
}

if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
if (Test-Path $payload7z) { Remove-Item $payload7z -Force }
if (Test-Path $setupOut) { Remove-Item $setupOut -Force }

Write-Host "1/6 Running .NET RuntimeCore tests..."
dotnet test "$repoRoot\micro-runtime\CricZTV.MicroRuntime.sln" -c Release --verbosity minimal
if ($LASTEXITCODE -ne 0) { throw "RuntimeCore unit tests failed." }

Write-Host "2/6 Publishing single-file compressed CricZTV.exe ($Version)..."
dotnet publish "$repoRoot\micro-runtime\CricZTV.RuntimeHost\CricZTV.RuntimeHost.csproj" `
    -c Release -r win-x64 --self-contained true `
    -p:Version=$Version `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:IncludeAllContentForSelfExtract=true `
    -p:DebugType=None -p:DebugSymbols=false `
    -o $stageDir
if ($LASTEXITCODE -ne 0) { throw "Host publish failed." }

Write-Host "3/6 Staging headless QEMU/ADB/scrcpy Runtime\Engine..."
& "$PSScriptRoot\stage-engine.ps1" -OutputDir (Join-Path $stageDir "Runtime\Engine") -AndroidSdkDir $AndroidSdkDir -ScrcpyDir $ScrcpyDir

Write-Host "4/6 Compressing stage into solid LZMA2 archive (payload.7z)..."
Push-Location $stageDir
try {
    & $sevenZip a -t7z -mx=9 -md=64m -ms=on $payload7z *
    if ($LASTEXITCODE -ne 0) { throw "7z compression failed." }
}
finally {
    Pop-Location
}

Write-Host "5/6 Running Rust tests & building native Win32 setup stub..."
Push-Location "$repoRoot\micro-runtime\native-installer"
try {
    cargo test
    if ($LASTEXITCODE -ne 0) { throw "Native installer unit tests failed." }
    cargo build --release
    if ($LASTEXITCODE -ne 0) { throw "Native installer release build failed." }
}
finally {
    Pop-Location
}

$stubExe = "$repoRoot\micro-runtime\native-installer\target\x86_64-pc-windows-msvc\release\cricztv-setup.exe"
if (-not (Test-Path $stubExe)) { throw "Missing stub executable at $stubExe" }

Write-Host "6/6 Assembling self-extracting installer ($setupOut)..."
$payloadBytes = [System.IO.FileInfo]::new($payload7z).Length
$lenBytes = [System.BitConverter]::GetBytes([UInt64]$payloadBytes)
$magicBytes = [System.Text.Encoding]::ASCII.GetBytes("CRIC7Z01")

$outFs = [System.IO.File]::Create($setupOut)
try {
    $stubFs = [System.IO.File]::OpenRead($stubExe)
    try { $stubFs.CopyTo($outFs) } finally { $stubFs.Dispose() }

    $payFs = [System.IO.File]::OpenRead($payload7z)
    try { $payFs.CopyTo($outFs) } finally { $payFs.Dispose() }

    $outFs.Write($lenBytes, 0, $lenBytes.Length)
    $outFs.Write($magicBytes, 0, $magicBytes.Length)
}
finally {
    $outFs.Dispose()
}

# Verify appended archive header natively
& $setupOut --verify-payload | Write-Host
if ($LASTEXITCODE -ne 0) { throw "Setup payload self-verification failed!" }

$hostSizeMb = [math]::Round((Get-Item (Join-Path $stageDir "CricZTV.exe")).Length / 1MB, 2)
$engineSizeMb = [math]::Round((Get-ChildItem (Join-Path $stageDir "Runtime\Engine") -Recurse -File | Measure-Object Length -Sum).Sum / 1MB, 2)
$payload7zMb = [math]::Round((Get-Item $payload7z).Length / 1MB, 2)
$setupSizeMb = [math]::Round((Get-Item $setupOut).Length / 1MB, 2)
$setupSha256 = (Get-FileHash $setupOut -Algorithm SHA256).Hash.ToLowerInvariant()

$bom = [ordered]@{
    version = $Version
    setup_exe = [System.IO.Path]::GetFileName($setupOut)
    setup_sha256 = $setupSha256
    setup_size_mb = $setupSizeMb
    stub_size_mb = [math]::Round((Get-Item $stubExe).Length / 1MB, 3)
    payload_7z_mb = $payload7zMb
    installed_host_mb = $hostSizeMb
    installed_engine_mb = $engineSizeMb
    installed_total_payload_mb = [math]::Round($hostSizeMb + $engineSizeMb, 2)
}
$bomJson = Join-Path $distDir "BOM-$Version.json"
$bom | ConvertTo-Json -Depth 4 | Set-Content -Path $bomJson -Encoding UTF8
"$setupSha256  $([System.IO.Path]::GetFileName($setupOut))" | Set-Content -Path (Join-Path $distDir "SHA256SUMS.txt") -Encoding UTF8

if ($CopyToEDrive -and (Test-Path "E:\")) {
    $eDest = "E:\$([System.IO.Path]::GetFileName($setupOut))"
    Copy-Item $setupOut -Destination $eDest -Force
    Write-Host "Copied verified installer to $eDest"
}

Write-Host ""
Write-Host "=== BUILD SUMMARY ==="
Write-Host "Setup EXE   : $setupOut ($setupSizeMb MB)"
Write-Host "Setup SHA256: $setupSha256"
Write-Host "Host Binary : $hostSizeMb MB"
Write-Host "Engine Dir  : $engineSizeMb MB (7z compressed: $payload7zMb MB)"
