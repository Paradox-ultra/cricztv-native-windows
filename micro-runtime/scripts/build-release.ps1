param(
    [string]$Version = "8.0.0",
    [switch]$IncludeLocalApkInPayload = $false
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$dotnet = "C:\Program Files\dotnet\dotnet.exe"
$stageDir = Join-Path $repoRoot "dist\micro-runtime-stage"
$payloadZip = Join-Path $repoRoot "micro-runtime\CricZTV.Installer\payload.zip"
$releaseOutDir = Join-Path $repoRoot "dist\release-$Version"

Write-Output "=== 1. Running CricZTV.RuntimeTests ==="
& $dotnet test (Join-Path $repoRoot "micro-runtime\CricZTV.MicroRuntime.sln") -c Release --verbosity normal
if ($LASTEXITCODE -ne 0) { throw "Tests failed." }

Write-Output "=== 2. Cleaning Stage & Output ==="
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
if (Test-Path $releaseOutDir) { Remove-Item $releaseOutDir -Recurse -Force }
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
New-Item -ItemType Directory -Path $releaseOutDir -Force | Out-Null

Write-Output "=== 3. Publishing CricZTV.exe (Host) ==="
& $dotnet publish (Join-Path $repoRoot "micro-runtime\CricZTV.RuntimeHost\CricZTV.RuntimeHost.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:IncludeAllContentForSelfExtract=true `
    -p:DebugType=None -p:DebugSymbols=false `
    -o $stageDir
if ($LASTEXITCODE -ne 0) { throw "Host publish failed." }

Write-Output "=== 4. Staging Headless WHPX + gfxstream + scrcpy Engine ==="
& (Join-Path $PSScriptRoot "stage-engine.ps1") -OutputEngineDir (Join-Path $stageDir "Runtime\Engine")

# Copy docs and notices into stage
New-Item -ItemType Directory -Path (Join-Path $stageDir "Config") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stageDir "Data") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stageDir "Logs") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stageDir "Application") -Force | Out-Null
Copy-Item (Join-Path $repoRoot "ARCHITECTURE.md") -Destination $stageDir -Force
Copy-Item (Join-Path $repoRoot "README.md") -Destination $stageDir -Force

if ($IncludeLocalApkInPayload -and (Test-Path "C:\Users\chinm\Downloads\base.apk")) {
    Copy-Item "C:\Users\chinm\Downloads\base.apk" -Destination (Join-Path $stageDir "Application\base.apk") -Force
}

Write-Output "=== 5. Compressing MicroRuntime Payload ==="
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $payloadZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
$zipMb = (Get-Item $payloadZip).Length / 1MB
Write-Output ("Compressed payload.zip: {0:N2} MB" -f $zipMb)

Write-Output "=== 6. Publishing Single-File Setup Installer EXE ==="
& $dotnet publish (Join-Path $repoRoot "micro-runtime\CricZTV.Installer\CricZTV.Installer.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $releaseOutDir
if ($LASTEXITCODE -ne 0) { throw "Installer publish failed." }

# Also create portable ZIP for users who prefer portable extraction
$portableZip = Join-Path $releaseOutDir "CricZTV-MicroRuntime-$Version-win-x64-portable.zip"
[System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $portableZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

# Clean intermediate payload.zip so source tree stays clean
Remove-Item $payloadZip -Force

$setupExe = Join-Path $releaseOutDir "CricZTV-MicroRuntime-Setup.exe"
$setupRename = Join-Path $releaseOutDir "CricZTV-MicroRuntime-$Version-win-x64-Setup.exe"
Move-Item $setupExe $setupRename -Force

Get-ChildItem $releaseOutDir | Select-Object Name, @{N='MB';E={[math]::Round($_.Length/1MB,2)}}
