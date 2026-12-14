# CricZ TV MicroRuntime v8.0.0 — Forensic Performance & Stability Baseline

Captured on the target Windows 11 x64 laptop before applying v8.1 fixes (`tag: v8.0.0`, commit `90d597c`).

## 1. Test Environment

- **OS:** Microsoft Windows 11 Home Single Language x64 (Build `26300`)
- **CPU:** AMD Ryzen 7 7445HS (6 cores / 12 logical processors, virtualization enabled, WHPX active)
- **Physical RAM:** `15.31 GiB` (`16,438,382,592` bytes)
- **GPUs:** NVIDIA GeForce RTX 4050 Laptop GPU (`Driver 32.0.15.9597`) + AMD Radeon 740M Graphics (`Driver 32.0.31018.1`)
- **Provisioned v8.0.0 System Image:** `system-images;android-34;google_apis_playstore;x86_64` (Android 14)

---

## 2. Measured Baseline Metrics (`v8.0.0`)

### A. Startup & Stability
- **Clean Warm Boot to First Viewport Attach:** `79.0 s` (`60.9 s` QEMU/Android boot + `18.1 s` repeated package-disable, APK install check, launch, and scrcpy connect)
- **Critical Defect — Reconnect Storm:** In user session logs (`20:06:15`–`20:08:59`), `Viewport attached=True` repeated **18 times in 164 seconds** (~every `6–10 s`), re-running `am start -W -S` (force-stopping `CricZTV` every ~9 s) and re-attaching `scrcpy`. Reproduced in controlled baseline capture (`20:26:03`, `20:26:22`, `20:26:28`).
- **Critical Defect — Bluetooth Crash Loop:** `logcat` confirmed:
  `ActivityManager: Scheduling restart of crashed service com.google.android.bluetooth/com.android.bluetooth.btservice.AdapterService in 1000ms for connection`
  `com.android.bluetooth`, `com.google.android.bluetooth`, and `com.android.bluetoothmidiservice` were never disabled in `ProfileProvisioner.StrippablePackages`, causing repeated system crash dialogs and CPU/log churn because the headless VM has no Bluetooth packet streamer (`netsim`).

### B. Memory Footprint (Measured per Process)

| Process | Private Memory (`MB`) | Working Set (`MB`) | CPU Time (`s`) |
| --- | ---: | ---: | ---: |
| `qemu-system-x86_64-headless.exe` | `4,550.8 MB` | `3,476.1 MB` | `201.3 s` |
| `CricZTV.exe` (WPF Host) | `138.0 MB` | `158.4 MB` | `7.0 s` |
| `scrcpy.exe` (Display/Audio) | `5.3 MB` | `16.3 MB` | `0.1 s` |
| `adb.exe` (Port 5037 + Port 5039) | `6.9 MB` (`3.7 + 3.2`) | `24.8 MB` (`14.0 + 10.8`) | `0.3 s` |
| **Total Attributable Host Private RAM** | **`4,701.0 MB` (`4.59 GiB`)** | **`3,675.6 MB`** | **`208.7 s`** |

- **Guest Android Memory (`free -m`):** `2,978 MB` total, `2,501 MB` used, `477 MB` free, `62 MB` swap used, `353` running processes.
- **Root Causes of >3–4.5 GB RAM:**
  1. `ProfileProvisioner` allocated `hw.ramSize=3072` (resulting in `4.55 GB` host private commit by QEMU/gfxstream) without adaptive host sizing or low-memory tuning.
  2. `com.android.bluetooth` / `com.google.android.bluetooth` crash-restart loop and unthrottled Google/system background apps stayed active.

### C. Disk & Network Transfer Breakdown (`v8.0.0`)

| Component | Transfer / Download | Extracted Disk Footprint | Root Cause |
| --- | ---: | ---: | --- |
| `CricZTV-MicroRuntime-8.0.0-win-x64-Setup.exe` | `312.61 MiB` (`327,798,525 B`) | `155.11 MiB` (`CricZTV.exe`) + `248.13 MiB` (`Runtime/Engine`) | Bundled **two** full self-contained `.NET 8 WPF` runtimes (`Setup.exe` + `CricZTV.exe`), plus duplicate `gles_swiftshader`/`vk_swiftshader` & unneeded engine binaries |
| `Application/base.apk` | `13.72 MiB` (`14,382,442 B`) | `13.72 MiB` | Fetched from GitHub Release when absent locally |
| Official `android-34;google_apis_playstore;x86_64` | `1,440.8 MiB` (`x86_64-34_r14.zip`) | `3,088.11 MiB` (`Runtime/System`) | Phone Play Store system image selected instead of leaner `android-36;android-tv;x86_64` (`944.2 MB`) or cached local reuse |
| `Runtime/Profile` (`ram.img` + `userdata-qemu.img.qcow2`) | `0 B` | `3,742.48 MiB` | `ram.img` (`3,072.1 MB`) created unconditionally even with `-no-snapshot-load -no-snapshot-save` because `-no-snapshot` was not passed |
| **Total First-Run Transfer / Disk** | **`~1.77 GiB` (`~1.90 GB` decimal, >2 GB with retries)** | **`7,247.59 MiB` (`7.08 GiB`)** | |
