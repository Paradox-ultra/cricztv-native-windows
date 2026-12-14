# CricZ TV MicroRuntime — Windows 11 x64 (`v8.1.0`)

**CricZ TV MicroRuntime** is a compact, self-contained Android execution environment for Windows 11 x64 engineered to run the genuine, unmodified **CricZ TV (`base.apk` / `com.pro.cricztv` v7.0)** desktop-first in **Tablet Landscape** with hardware GPU (`WHPX` + `gfxstream` / `d3d11va`), WASAPI audio output, and responsive video player keyboard controls.

> **Architectural Transparency:** Android APKs containing ARM64 native libraries (`libaarvik.so`, `libffmpegJNI.so`, `libdav1dJNI.so`) require a Linux kernel with Binder IPC, ART, NativeBridge (`libndk_translation.so`), SurfaceFlinger, and MediaCodec. CricZ TV MicroRuntime executes the real Android APK inside a stripped headless **WHPX + `gfxstream` x86_64 micro-VM** (`-qemu -m 1536` Balanced cap) paired with an owned borderless `scrcpy` D3D11 overlay (`ScrcpyOverlayHost`) integrated cleanly into a single Windows 11 desktop window (`CricZTV.exe`). See [ARCHITECTURE.md](ARCHITECTURE.md) and [Performance Results](docs/performance/RESULTS.md).

---

## What's New in `v8.1.0`

- **57.8% Smaller Installer (`312.61 MiB` -> `138.2 MB`):** Replaced the duplicated `.NET 8 WPF` installer with a **`488 KB` native Rust Win32 + LZMA2 `.7z`** self-extracting installer (`micro-runtime/native-installer/`) paired with compressed single-file `CricZTV.exe` (**`68.76 MB`** vs `155.11 MB`). Supports GUI, `--silent`, `--repair`, `--install-dir`, `--apk`, and `--uninstall`.
- **2.4x Faster Warm Boot (`60.9 s` -> `24.9–26.0 s`):** Fixed `userdata-qemu.img.qcow2` detection in `RuntimeManager` (stopping accidental `-wipe-data` on every boot) and gated one-time package stripping via `ProfileProvisionVersion`.
- **Zero Bluetooth Crash Popups:** Explicitly disables `com.android.bluetooth`, `com.google.android.bluetooth`, and `com.android.bluetoothmidiservice` + `bluetooth_on=0` (`dumpsys activity services bluetooth` -> `(nothing)`).
- **Eliminated `scrcpy` 9s Reconnect Crash Loop:** Replaced fragile cross-process `SetParent(WS_CHILD)` with `ScrcpyOverlayHost` (`GWLP_HWNDPARENT` + `WS_EX_TOOLWINDOW` + debounced `SetWindowPos`), hiding the viewport cleanly behind WPF modals (zero airspace bugs) and reattaching without force-stopping `CricZTV`.
- **Lower RAM & Adaptive Presets (`Settings` Modal):** Added `HostHardwareDetector` (`Auto`, `Low 1280 MB`, `Balanced 1536 MB`, `Performance 2048 MB`), reducing guest RAM from `2,978 MB` to `1,470 MB` (`-qemu -m`) and lowering idle host Private RAM from `4,701 MB` to **`2,960–3,048 MB`**.
- **Responsive Tablet Landscape Tiers (No Restarts):** Automatically adapts across `1280×800@160`, `1600×900@180`, and `1920×1080@200` on resize/fullscreen (all `smallestWidthDp >= 800`).
- **Resumable System Provisioning:** HTTP `Range` `.part` resume, 7-day cached Google XML metadata, SHA-1 integrity checks, same-volume `File.Move`, disk-space prechecks, and upgrade-safe preservation of `Data/` & `Runtime/System/`.

---

## Video Player Keyboard Controls

- `Space` / `K` — Play / Pause
- `Left` / `J` — Rewind 10s (DPAD Left in menus)
- `Right` / `L` — Fast Forward 10s (DPAD Right in menus)
- `Up` / `Down` — Volume Up / Down (DPAD Up/Down in menus)
- `M` — Mute / Unmute
- `F` / `F11` — Toggle Fullscreen (switches Android tier dynamically without flipping orientation)
- `R` — Cycle Resize Mode (`Fit` / `Fill` / `Crop`)
- `X` — Lock / Unlock Player Controls
- `P` — Picture-in-Picture / Floating Mode
- `S` — Audio / Video / Speed Track Settings
- `Esc` / `Backspace` — Exit Fullscreen or Back

---

## Build, Test & Package (`win-x64`)

```powershell
# Run .NET RuntimeCore tests (13 tests)
dotnet test micro-runtime\CricZTV.MicroRuntime.sln -c Release --verbosity normal

# Run native Rust installer tests (3 tests)
cd micro-runtime\native-installer ; cargo test

# Build compressed self-extracting installer (requires .NET 8 SDK, Rust MSVC, 7-Zip, Android SDK emulator, scrcpy)
powershell -ExecutionPolicy Bypass -File micro-runtime\scripts\build-release.ps1 -Version "8.1.0" -CopyToEDrive
```

Outputs under `dist\`:
- `CricZTV-MicroRuntime-8.1.0-win-x64-Setup.exe` (`138.2 MB` native Rust + LZMA2 self-extracting installer)
- `BOM-8.1.0.json` & `SHA256SUMS.txt`

---

## Documentation

- [System Architecture & Feasibility Specification](ARCHITECTURE.md)
- [v8.0.0 Forensic Performance Baseline](docs/performance/BASELINE.md)
- [v8.1.0 Performance, Memory & Live Test Results](docs/performance/RESULTS.md)
- [Configuration Schema & Migration Guide (`runtime.json` v2)](docs/CONFIG_AND_MIGRATION.md)
- [APK Reverse-Engineering Findings](docs/REVERSE_ENGINEERING.md)
