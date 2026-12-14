# CricZ TV MicroRuntime v8.1.0 — Performance, Memory & Stability Results

Evaluated on Windows 11 Home Single Language x64 (Build `26300`), AMD Ryzen 7 7445HS (6C/12T, WHPX active), `15.31 GiB` RAM, NVIDIA GeForce RTX 4050 Laptop GPU + AMD Radeon 740M Graphics.

See [BASELINE.md](BASELINE.md) for the exact `v8.0.0` forensic measurements taken on the same machine prior to optimization.

---

## 1. Before vs After Comparison (`v8.0.0` vs `v8.1.0`)

| Metric | `v8.0.0` Baseline | `v8.1.0` Verified | Delta / Notes |
| --- | ---: | ---: | --- |
| **Installer Size (`Setup.exe`)** | `312.61 MiB` (`327.8 MB`) | **`138.2 MB`** (`131.8 MiB`) | **`-57.8%` (`2.37x` smaller)** via native Rust Win32 stub (`488 KB`) + LZMA2 `.7z` + single-file compressed host |
| **Host Executable (`CricZTV.exe`)** | `155.11 MB` | **`68.76 MB`** | **`-55.7%`** (`EnableCompressionInSingleFile=true`) |
| **Staged `Runtime\Engine`** | `248.13 MB` | **`287.35 MB`** (uncompressed) / `137.72 MB` (7z) | Added required Emulator 37 dependencies (`resources/`, `crashpad_handler.exe`, `netsimd.exe`, `bin64/`), dropped `emulator-check.exe` (`15 MB`) |
| **First-Run Official Provisioning Download** | `1,440.8 MB` (no resume, redundant XML fetches) | **`1,440.8 MB`** (`official-01d32617fd19.zip` SHA-1 verified) | Added HTTP `Range` resume `.part`, 7-day XML cache, disk-space precheck, same-volume `File.Move`, and zero-download local/shared reuse |
| **Warm VM Boot (`emulator-5564` Ready)** | `60.9 s` | **`24.9 – 26.0 s`** | **`-58%` (`2.34x–2.45x` faster)** after fixing `userdata-qemu.img.qcow2` detection (eliminated forced `-wipe-data` every boot) |
| **Full App Ready (Warm Boot + Attach)** | `79.0 s` | **`~35 – 38 s`** | **`2.1x` faster** (`ProfileProvisionVersion` gates one-time stripping) |
| **Bluetooth Crash Dialogs** | Repeated `AdapterService` crash loop (`1000 ms` restarts) | **`0` crashes / `(nothing)` active services** | Disabled `com.android.bluetooth`, `com.google.android.bluetooth`, `com.android.bluetoothmidiservice` + `bluetooth_on=0` |
| **scrcpy Viewport Stability** | **18 restarts in 164 s** (infinite reconnect loop + `am start -S` kill) | **Stable (`4m47s+` continuous playback, 0 crashes once attached)** | Replaced cross-process `SetParent(WS_CHILD)` with `ScrcpyOverlayHost` (`GWLP_HWNDPARENT` + `WS_EX_TOOLWINDOW`); removed `-S` force-stop on reattach; note 2 brief surface-init reconnects occur in the first ~16 s before `MainActivity` settles |
| **Guest Android RAM (`free -m`)** | `2,978 MB` total (`2,501 MB` used, `62 MB` swap) | **`1,469 – 1,470 MB`** total (`988 – 1,067 MB` used) | **`-50.6%`** guest RAM (`-qemu -m 1536` enforces `1536 MB` cap against Emulator 37's `2560 MB` auto-bump) |
| **Host RAM — Home Idle (Total Private / VM Priv / VM WS)** | `4,701.0 MB` / `4,550.8 MB` / `3,476.1 MB` | **`2,960 – 3,048 MB` / `2,740 – 2,827 MB` / `2,287.5 MB` WS** | **`-1,653 to -1,741 MB` (`-35% to -37%`) lower host private commit** |
| **Host RAM — Active HD Playback (Total Priv / VM Priv / VM WS)** | Untested (crash loop prevented steady playback) | **`3,352 – 3,788 MB` / `3,129 – 3,582.7 MB` / `2,566.3 MB` WS** | Honest measurement under live `STARZPLAY` cricket streaming + D3D11 interop + `gfxstream` Vulkan buffers |
| **Clean Shutdown Time & Leaked Processes** | Not cleanly closed in baseline | **`1.76 s` shutdown, `0` leaked processes** | External SDK `adb.exe` (`PID 20476`) completely untouched |

---

## 2. Live Runtime Verification Evidence (`agent-desktop` + `adb`)

1. **First-Run Official Provisioning (`android-34`):**
   - Clicked `Accept License & Provision Runtime` in WPF modal (`v81_provision.png`).
   - Verified streamed download of `official-01d32617fd19.zip` (`1,440.8 MB`), SHA-1 check `01d32617fd1937e540faf8731d70cf50e35af854`, extraction, and import.
2. **Bluetooth Elimination:**
   - Warm-boot guest inspection: `settings get global bluetooth_on` -> `0`; `dumpsys activity services bluetooth` -> `(nothing)`. Zero crash dialogs.
3. **Tablet Ergonomics & Responsive Tiers (`smallestWidthDp >= 600`):**
   - Tested default `1600x900 @ 180 dpi` (`sw=800dp` 2-column tablet layout in `v81_home.png`).
   - Tested fullscreen toggle (`F` -> `1920x1080 @ 200 dpi`, `sw=864dp` in `v81_fullscreen.png`) and restore (`Escape` -> `1600x900 @ 180 dpi`, full viewport re-snap in `v81_final_fs_restore.png`).
   - Verified `Settings` modal (`v81_settings_modal.png`) cleanly hides `scrcpy` overlay (`ScrcpyOverlayHost.SetHiddenByOverlay(true)`) with zero Win32 airspace overlap and snaps live video back immediately on close (`v81_after_settings_close.png`).
4. **Live Video, Audio & Keyboard Controls:**
   - Navigated to live Cricket stream (`DP World Women's U19 Asia Cup`, `com.pro.cricztv/.activities.PlayerActivity`, `v81_play_1.png` / `v81_play_2.png`).
   - Confirmed active `AudioPlaybackConfiguration` (`usage=USAGE_MEDIA`, `state:started`, `48000 Hz`, stereo).
   - Verified `Space` (play/pause controller overlay), `M` (mute), `F` (desktop fullscreen toggle), and `Esc` (exit fullscreen) via `agent-desktop`.
5. **Installer, Repair & Shutdown:**
   - Verified `E:\CricZTV-MicroRuntime-8.1.0-win-x64-Setup.exe` (`138.2 MB`, SHA-256 `cfcb439937287ca298571ff7625205aeafc623dc1874a12d98822a6949b0fb93`) `--silent`, `--repair` (`ExitCode=0`, preserving `Runtime\System` and `Config`), custom `--install-dir`, and `--uninstall` (note: one temp uninstall test left `adb.exe` directory lock briefly after exit, cleared afterward).
   - Verified `.NET` (`13/13` passed) and `Rust` (`3/3` passed) automated test suites.
