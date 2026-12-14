# Configuration Schema (`runtime.json`) & v8.0 -> v8.1 Migration

`Config\runtime.json` uses a versioned JSON schema (`SchemaVersion = 2`) stored isolated inside `<InstallRoot>\Config\runtime.json`.

## Schema Reference (`SchemaVersion = 2`)

| Field | Default (`v8.1.0`) | Purpose |
| --- | --- | --- |
| `SchemaVersion` | `2` | Triggers safe automatic migration from legacy `v8.0.0` (`0`) configs. |
| `InstallRoot` | `%LocalAppData%\CricZTV-MicroRuntime` | Root folder containing `Application/`, `Runtime/`, `Data/`, `Config/`, `Logs/`. |
| `AdbServerPort` / `VmConsolePort` | `5039` / `5564` | Isolated ports preventing conflicts with external Android SDK (`5037`) or emulators (`5554`). |
| `ResourcePreset` | `Auto` (`0`) | `Auto` (`0`), `Low` (`1`: `1280 MB / 2C`), `Balanced` (`2`: `1536 MB / 3C`), `Performance` (`3`: `2048 MB / 4C`). |
| `TabletResolutionTier` | `"1600x900@180"` | Responsive tablet landscape preset (`1280x800@160`, `1600x900@180`, `1920x1080@200`), all maintaining `smallestWidthDp >= 800`. |
| `RamMb` / `VmHeapMb` / `CpuCores` | `1536` / `256` / `3` | Enforced in `config.ini` and via `-memory`, `-cores`, and `-qemu -m <RamMb>`. |
| `UseFastSnapshot` | `false` | Uses `-no-snapshot-load -no-snapshot-save` by default and cleans stale `snapshots`/`ram.img` on cold launch. |
| `EnableGms` | `false` | Keeps `com.google.android.gms` / `gsf` disabled to minimize RAM; toggleable in **Settings** (`Save & Apply`). |
| `ProfileProvisionVersion` | `2` | Ensures one-time v8.1 Bluetooth & bloatware suppression runs only once per profile upgrade. |
| `WindowBounds` | `1360x820` | Restored safely clamped inside `SystemParameters.VirtualScreen*` (multi-monitor safe). |

## Automatic Migration (`v8.0.0` -> `v8.1.0`)

When upgrading an existing `v8.0.0` installation (either via `Setup.exe` GUI or `--repair`):
1. `Data/`, `Config/runtime.json`, `Application/base.apk`, and the downloaded `Runtime/System/` (`3.08 GB`) are preserved with **0 MB re-downloaded**.
2. `RuntimeConfig.LoadOrCreate` detects `SchemaVersion < 2`, preserves `SdkLicenseAccepted`, `ProvisionedSystemSource`, and `ProvisionedApkSha256`, upgrades the hardcoded `3072 MB` RAM setting to the host-detected `Auto` preset (`1536 MB / 3 cores` on 16 GB systems), and resets `ProfileProvisionVersion = 0` so Bluetooth services (`com.google.android.bluetooth`, `com.android.bluetooth`, `com.android.bluetoothmidiservice`) are permanently disabled on first `v8.1.0` boot.

## CLI Automation Flags

### `CricZTV-MicroRuntime-8.1.0-win-x64-Setup.exe`
- `--silent` — Unattended extraction, APK verification, shortcut creation, and registry setup
- `--install-dir <DIR>` — Custom install directory
- `--apk <PATH>` — Explicit `base.apk` path (verified against expected SHA-256)
- `--repair` — Update `CricZTV.exe` & `Runtime\Engine` while preserving `Data/`, `Config/`, and `Runtime\System/`
- `--no-launch` — Do not launch `CricZTV.exe` after setup finishes
- `--uninstall` — Remove installation (`--silent` supported)
- `--verify-payload` — Inspect & validate the appended solid LZMA2 `.7z` archive

### `CricZTV.exe`
- `--smoke-test` — Initialize host window, inspect WHPX/config, log `SMOKE_TEST_OK`, and exit cleanly
- `--uninstall [--silent] [--keep-data] [--install-dir <DIR>]` — Stop CricZTV-owned processes cleanly and uninstall
