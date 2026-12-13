# CricZTV — Native Windows Reconstruction (Phase 0)

This is a **native Windows reconstruction workspace**, not an Android emulator wrapper.

## Status

- [x] Initial APK archive inspection and static DEX string indicators.
- [x] Native Windows WPF shell.
- [x] Windows x64 GitHub Actions build workflow for a self-contained EXE and MSI preview installer.
- [ ] Full Apktool decode.
- [ ] JADX decompilation and REA investigation.
- [ ] Verified UI, API, authentication and playback reconstruction.
- [ ] Feature-complete Windows release and device testing.

The uploaded APK is intentionally excluded from this public repository. Place your own authorized copy at `input/base.apk` to run the local analysis script.

## Initial APK evidence

- APK archive: approximately 13.72 MiB.
- DEX files: `classes.dex`, `classes2.dex`.
- Package/class indicators include `com.pro.cricztv`.
- Activity indicators: `SplashActivity`, `MainActivity`, `PlayerActivity`, `LandscapeActivity`, `TvActivity`.
- Media indicators: AndroidX Media3 ExoPlayer, HLS and DASH.
- Firebase indicators: Analytics, Messaging, Remote Config.
- Native `.so` libraries are ARM64/ARM32 Android libraries, not Windows x64 binaries.

See `analysis/INITIAL_FINDINGS.md`. These are static indicators, not a complete behavioral analysis.

## Reverse-engineering tools

- [REA](https://github.com/morluto/rea) for guided investigation.
- [Apktool](https://github.com/iBotPeaches/Apktool) for resources and Smali.
- [JADX](https://github.com/skylot/jadx) for DEX decompilation.

Apktool and REA do not convert Android code to Windows. The Windows application must be implemented natively from verified behavior.

## Decode on Windows

Requirements: Windows 11 x64, Java, Apktool JAR, JADX, .NET 8 SDK and Visual Studio 2022.

Put the APK at `input/base.apk`, set `APKTOOL_JAR` and `JADX_BIN`, then run:

```powershell
Set-ExecutionPolicy -Scope Process Bypass
.\tools\decode-apk.ps1
```

## Native Windows app

The current starter is a native WPF desktop shell targeting `net8.0-windows`. It does not use an emulator, Android runtime, ADB or APK launcher. It is not yet feature-complete; backend URLs, credentials, stream sources and DRM behavior are not guessed or bypassed.

## Build locally

```powershell
dotnet publish .\src\CricZTV.Windows\CricZTV.Windows.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

## GitHub Actions preview build

Pushes affecting `src/`, `installer/` or `.github/workflows/windows-build.yml` trigger a Windows x64 build. The workflow publishes a self-contained EXE and packages it into an MSI. The artifacts are **preview builds of the current UI shell**, not a feature-complete recreation.