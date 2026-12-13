param(
    [string]$AndroidSdkPath = (Join-Path $env:LOCALAPPDATA "Android\Sdk"),
    [string]$ScrcpySourcePath = "C:\Users\chinm\Documents\CricZTV-Android-Runner\scrcpy",
    [Parameter(Mandatory = $true)]
    [string]$OutputEngineDir
)

$ErrorActionPreference = "Stop"

$emuDir = Join-Path $AndroidSdkPath "emulator"
if (-not (Test-Path (Join-Path $emuDir "emulator.exe"))) {
    throw "Android emulator binary not found under $emuDir"
}
if (-not (Test-Path (Join-Path $ScrcpySourcePath "scrcpy.exe"))) {
    throw "scrcpy binary not found under $ScrcpySourcePath"
}

if (Test-Path $OutputEngineDir) {
    Remove-Item $OutputEngineDir -Recurse -Force
}
New-Item -ItemType Directory -Path $OutputEngineDir -Force | Out-Null

# 1. Core headless emulator & disk tools (excluding Qt GUI, 3D room macros, skins, validation layers)
$rootBins = @(
    "emulator.exe",
    "emulator-check.exe",
    "qemu-img.exe",
    "e2fsck.exe",
    "resize2fs.exe",
    "tune2fs.exe",
    "LICENSE",
    "NOTICE.txt",
    "source.properties",
    "package.xml"
)
foreach ($f in $rootBins) {
    $src = Join-Path $emuDir $f
    if (Test-Path $src) {
        Copy-Item $src -Destination $OutputEngineDir -Force
    }
}

Get-ChildItem $emuDir -File -Filter "*.dll" | Copy-Item -Destination $OutputEngineDir -Force

# 2. Headless QEMU x86_64 binary + MSVC runtime
$qemuOut = Join-Path $OutputEngineDir "qemu\windows-x86_64"
New-Item -ItemType Directory -Path $qemuOut -Force | Out-Null
$qemuSrc = Join-Path $emuDir "qemu\windows-x86_64"
Copy-Item (Join-Path $qemuSrc "qemu-system-x86_64-headless.exe") -Destination $qemuOut -Force
Get-ChildItem $qemuSrc -File -Filter "*.dll" | Copy-Item -Destination $qemuOut -Force

# 3. Minimal lib64 (gfxstream, ANGLE, Vulkan loader, SwiftShader fallback; NO 300MB+ Qt6WebEngine)
$lib64Out = Join-Path $OutputEngineDir "lib64"
New-Item -ItemType Directory -Path $lib64Out -Force | Out-Null
Get-ChildItem (Join-Path $emuDir "lib64") -File -Filter "*.dll" | Copy-Item -Destination $lib64Out -Force

foreach ($sub in @("gles_angle", "gles_swiftshader")) {
    $srcSub = Join-Path $emuDir "lib64\$sub"
    if (Test-Path $srcSub) {
        Copy-Item $srcSub -Destination (Join-Path $lib64Out $sub) -Recurse -Force
    }
}

$vkOut = Join-Path $lib64Out "vulkan"
New-Item -ItemType Directory -Path $vkOut -Force | Out-Null
foreach ($vkFile in @("vulkan-1.dll", "vk_swiftshader.dll", "vk_swiftshader_icd.json")) {
    $srcVk = Join-Path $emuDir "lib64\vulkan\$vkFile"
    if (Test-Path $srcVk) {
        Copy-Item $srcVk -Destination $vkOut -Force
    }
}

# 4. Minimal lib config & pc-bios
$libOut = Join-Path $OutputEngineDir "lib"
New-Item -ItemType Directory -Path $libOut -Force | Out-Null
foreach ($libFile in @("advancedFeatures.ini", "hardware-properties.ini", "ca-bundle.pem", "emu-original-feature-flags.protobuf", "emulator_access.json", "hostapd.conf")) {
    $srcLib = Join-Path $emuDir "lib\$libFile"
    if (Test-Path $srcLib) {
        Copy-Item $srcLib -Destination $libOut -Force
    }
}
Copy-Item (Join-Path $emuDir "lib\pc-bios") -Destination (Join-Path $libOut "pc-bios") -Recurse -Force

# 5. scrcpy + ADB (single shared adb.exe inside scrcpy/ and linked/referenced by platform-tools/)
$scrcpyOut = Join-Path $OutputEngineDir "scrcpy"
New-Item -ItemType Directory -Path $scrcpyOut -Force | Out-Null
foreach ($item in Get-ChildItem $ScrcpySourcePath -File) {
    if ($item.Name -notin @("open_a_terminal_here.bat", "scrcpy-noconsole.vbs", "adb.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll")) {
        Copy-Item $item.FullName -Destination $scrcpyOut -Force
    }
}

# Also place adb in platform-tools/ for emulator compatibility if needed
$ptOut = Join-Path $OutputEngineDir "platform-tools"
New-Item -ItemType Directory -Path $ptOut -Force | Out-Null
foreach ($adbFile in @("adb.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll")) {
    $srcAdb = Join-Path $ScrcpySourcePath $adbFile
    if (Test-Path $srcAdb) {
        Copy-Item $srcAdb -Destination $ptOut -Force
    }
}

$totalBytes = (Get-ChildItem $OutputEngineDir -Recurse -File | Measure-Object Length -Sum).Sum
Write-Output ("Staged CricZTV Runtime Engine: {0:N2} MB ({1:N0} bytes) at {2}" -f ($totalBytes / 1MB), $totalBytes, $OutputEngineDir)
