# CricZ TV MicroRuntime — Windows 11 x64

**CricZ TV MicroRuntime** is a dedicated, self-contained Android execution environment for Windows 11 x64 built to run the genuine, unmodified **CricZ TV (`base.apk` / `com.pro.cricztv` v7.0)** desktop-first in **Tablet Landscape (`1920×1080 @ 200 dpi`)** with hardware GPU acceleration, WASAPI audio output, and full video player keyboard controls.

> **Architectural Transparency:** Android APKs containing ARM64 native libraries (`libaarvik.so`, `libffmpegJNI.so`, `libdav1dJNI.so`) require a Linux kernel with Binder IPC, ART, NativeBridge (`libndk_translation.so` / Berberis), SurfaceFlinger, and MediaCodec. CricZ TV MicroRuntime executes the real Android APK inside a headless, stripped **WHPX + `gfxstream` x86_64 micro-VM** embedded directly inside a single Windows 11 desktop window (`CricZTV.exe`). See [ARCHITECTURE.md](ARCHITECTURE.md) for the full architecture comparison, dependency map, measurements, and legal licensing boundary.
>
> The earlier native `.NET 8 WPF + LibVLC` reconstruction is preserved under [`src/`](src/).

---

## Key Features

- **Dedicated Desktop Host (`CricZTV.exe`):** Native .NET 8 WPF/Win32 desktop application with Taskbar & Alt+Tab integration, dark title bar, crash recovery watchdog, Job Object process-tree cleanup (no orphaned background VMs), and isolated storage (`Data/`, `Logs/`, `Config/`).
- **Always Tablet Landscape (No Lag):** Boots directly into `1920×1080 @ 200 dpi` (`sw864dp` widescreen 2-column tablet layout) using **Windows Hypervisor Platform (WHPX)** CPU virtualization and **`gfxstream`** host GPU acceleration (NVIDIA/AMD/Intel Vulkan + ANGLE).
- **Video Player Keyboard Controls:**
  - `Space` / `K` — Play / Pause
  - `Left` / `J` — Rewind 10s (DPAD Left in menus)
  - `Right` / `L` — Fast Forward 10s (DPAD Right in menus)
  - `Up` / `Down` — Volume Up / Down (DPAD Up/Down in menus)
  - `M` — Mute / Unmute
  - `F` / `F11` — Toggle Fullscreen
  - `R` — Cycle Resize Mode (`Fit` / `Fill` / `Crop`)
  - `X` — Lock / Unlock Player Controls
  - `P` — Picture-in-Picture / Floating Mode
  - `S` — Audio / Video / Speed Track Settings
  - `Esc` / `Backspace` — Exit Fullscreen or Back
- **Stripped & Isolated Micro-Profile:** Runs on isolated ADB port `5039` and VM port `5564`, disables 24 non-essential system/Google bloat apps (Play Store, Chrome, Launcher, SetupWizard, Mail, Maps, Camera, etc.), strips virtual cameras/mic/sensors, and verifies `base.apk` SHA-256 integrity.
- **Legal Official System Provisioning:** Bundled open-source engine (`qemu-system-x86_64-headless`, `gfxstream`, `ANGLE`, `adb`, `scrcpy`) with first-run official x86_64 Android system runtime provisioning (imports from local SDK if present, or downloads directly from Google's official repository after explicit user license acceptance — zero proprietary Google system images redistributed on GitHub).

---

## Build & Package (`win-x64`)

```powershell
# Run automated unit tests
dotnet test micro-runtime\CricZTV.MicroRuntime.sln -c Release --verbosity normal

# Build standalone installer EXE and portable ZIP
powershell -ExecutionPolicy Bypass -File micro-runtime\scripts\build-release.ps1 -Version "8.0.0"
```

Outputs under `dist\release-8.0.0\`:
- `CricZTV-MicroRuntime-8.0.0-win-x64-Setup.exe` (self-extracting Windows 11 x64 installer + uninstaller)
- `CricZTV-MicroRuntime-8.0.0-win-x64-portable.zip`

---

## Documentation

- [System Architecture & Feasibility Specification](ARCHITECTURE.md)
- [APK Reverse-Engineering Findings](docs/REVERSE_ENGINEERING.md)
- [Native WPF Reconstruction Notes (Legacy `src/`)](docs/ARCHITECTURE.md)
