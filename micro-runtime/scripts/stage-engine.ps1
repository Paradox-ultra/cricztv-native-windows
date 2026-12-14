param(
    [Parameter(Mandatory = $true)]
    [string]$OutputDir,
    [string]$AndroidSdkDir = "$env:LOCALAPPDATA\Android\Sdk",
    [string]$ScrcpyDir = ""
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path "$AndroidSdkDir\emulator\emulator.exe")) {
    throw "Android emulator SDK not found at $AndroidSdkDir\emulator"
}

if ([string]::IsNullOrWhiteSpace($ScrcpyDir)) {
    $cmd = Get-Command scrcpy.exe -ErrorAction SilentlyContinue
    if ($cmd) { $ScrcpyDir = Split-Path $cmd.Source -Parent }
}
if ([string]::IsNullOrWhiteSpace($ScrcpyDir)) {
    $wingetScrcpy = Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages\Genymobile.scrcpy*" -Directory -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($wingetScrcpy) {
        $found = Get-ChildItem $wingetScrcpy.FullName -Filter "scrcpy.exe" -Recurse -File | Select-Object -First 1
        if ($found) { $ScrcpyDir = $found.DirectoryName }
    }
}
if ([string]::IsNullOrWhiteSpace($ScrcpyDir)) {
    $toolsCache = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) "dist\tools\scrcpy"
    $cachedExe = Get-ChildItem $toolsCache -Filter "scrcpy.exe" -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cachedExe) {
        $ScrcpyDir = $cachedExe.DirectoryName
    } else {
        Write-Host "Downloading official Genymobile/scrcpy win64 release into $toolsCache..."
        New-Item -ItemType Directory -Force -Path $toolsCache | Out-Null
        $rel = Invoke-RestMethod -Uri "https://api.github.com/repos/Genymobile/scrcpy/releases/latest" -Headers @{ "User-Agent" = "CricZTV-Build" }
        $asset = $rel.assets | Where-Object { $_.name -match "^scrcpy-win64-.*\.zip$" } | Select-Object -First 1
        if (-not $asset) { throw "Could not find scrcpy-win64 zip asset in latest Genymobile/scrcpy release." }
        $zipTmp = Join-Path $toolsCache $asset.name
        Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $zipTmp -UseBasicParsing
        Expand-Archive -Path $zipTmp -DestinationPath $toolsCache -Force
        Remove-Item $zipTmp -Force -ErrorAction SilentlyContinue
        $cachedExe = Get-ChildItem $toolsCache -Filter "scrcpy.exe" -Recurse -File | Select-Object -First 1
        if ($cachedExe) { $ScrcpyDir = $cachedExe.DirectoryName }
    }
}
if ([string]::IsNullOrWhiteSpace($ScrcpyDir) -or -not (Test-Path "$ScrcpyDir\scrcpy.exe")) {
    throw "scrcpy binaries not found. Pass -ScrcpyDir explicitly."
}

Write-Host "Staging minimal CricZTV MicroRuntime engine from:"
Write-Host "  SDK   : $AndroidSdkDir"
Write-Host "  scrcpy: $ScrcpyDir"
Write-Host "  Dest  : $OutputDir"

if (Test-Path $OutputDir) { Remove-Item $OutputDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

# 1. Core emulator/QEMU executables & DLLs (omit 15 MB emulator-check.exe; WhpxDetector uses WinHvPlatform P/Invoke directly)
$emuDir = "$AndroidSdkDir\emulator"
foreach ($exe in @("emulator.exe", "crashpad_handler.exe", "netsimd.exe", "qemu-img.exe", "e2fsck.exe", "resize2fs.exe", "tune2fs.exe")) {
    $src = Join-Path $emuDir $exe
    if (Test-Path $src) {
        Copy-Item $src -Destination $OutputDir -Force
    }
}
Copy-Item "$emuDir\*.dll" -Destination $OutputDir -Force
if (Test-Path "$emuDir\bin64") {
    Copy-Item "$emuDir\bin64" -Destination "$OutputDir\bin64" -Recurse -Force
}
if (Test-Path "$emuDir\resources") {
    Copy-Item "$emuDir\resources" -Destination "$OutputDir\resources" -Recurse -Force
}

# 2. Headless QEMU x86_64 hypervisor binary + CRT DLLs (skip Qt GUI qemu-system-x86_64.exe)
$qemuSub = "$OutputDir\qemu\windows-x86_64"
New-Item -ItemType Directory -Force -Path $qemuSub | Out-Null
Copy-Item "$emuDir\qemu\windows-x86_64\qemu-system-x86_64-headless.exe" -Destination $qemuSub -Force
Copy-Item "$emuDir\qemu\windows-x86_64\*.dll" -Destination $qemuSub -Force -ErrorAction SilentlyContinue

# 3. Runtime graphics DLLs (skip 243 MB lib64\qt UI directory)
$lib64Dst = "$OutputDir\lib64"
New-Item -ItemType Directory -Force -Path $lib64Dst | Out-Null
Copy-Item "$emuDir\lib64\*.dll" -Destination $lib64Dst -Force -ErrorAction SilentlyContinue
foreach ($gDir in @("gles_angle", "gles_swiftshader")) {
    if (Test-Path "$emuDir\lib64\$gDir") {
        Copy-Item "$emuDir\lib64\$gDir" -Destination "$lib64Dst\$gDir" -Recurse -Force
    }
}
if (Test-Path "$emuDir\lib64\vulkan") {
    $vkDst = "$lib64Dst\vulkan"
    New-Item -ItemType Directory -Force -Path $vkDst | Out-Null
    foreach ($vkFile in @("vulkan-1.dll", "vk_swiftshader.dll")) {
        $vkSrc = "$emuDir\lib64\vulkan\$vkFile"
        if (Test-Path $vkSrc) {
            Copy-Item $vkSrc -Destination $vkDst -Force
        }
    }
}

# 4. QEMU BIOS & hardware firmware tables (avoid nesting pc-bios\pc-bios!)
$libDst = "$OutputDir\lib"
New-Item -ItemType Directory -Force -Path $libDst | Out-Null
Get-ChildItem "$emuDir\lib" -File | ForEach-Object { Copy-Item $_.FullName -Destination $libDst -Force }
Copy-Item "$emuDir\lib\pc-bios" -Destination "$libDst\" -Recurse -Force

# 5. Embedded display/audio bridge (scrcpy, excluding duplicate adb binary)
$scrcpyDst = "$OutputDir\scrcpy"
New-Item -ItemType Directory -Force -Path $scrcpyDst | Out-Null
Get-ChildItem $ScrcpyDir -File | Where-Object { $_.Name -notin @("adb.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll", "scrcpy-console.bat", "scrcpy-noconsole.vbs") } |
    ForEach-Object { Copy-Item $_.FullName -Destination $scrcpyDst -Force }

# 6. Isolated Android Debug Bridge (adb.exe)
$ptDst = "$OutputDir\platform-tools"
New-Item -ItemType Directory -Force -Path $ptDst | Out-Null
foreach ($f in @("adb.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll")) {
    $src = "$AndroidSdkDir\platform-tools\$f"
    if (Test-Path $src) {
        Copy-Item $src -Destination $ptDst -Force
    }
}

$totalBytes = (Get-ChildItem $OutputDir -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Staged Runtime\Engine complete: {0:N2} MB" -f ($totalBytes / 1MB))
