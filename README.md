# CricZTV — Native Windows Reconstruction (Phase 0)

This repository is a **native Windows reconstruction workspace**, not an Android emulator wrapper.

## Status
- [x] Inspect APK archive structure and extract static indicators.
- [x] Identify class/activity and media-stack strings.
- [ ] Full Apktool decode, JADX decompilation and REA workflow.
- [ ] Map screens, service/API contracts, authentication and playback.
- [ ] Implement feature parity and build/test Windows 11 x64 installer.

The original APK is deliberately **not included**. Place it locally at `input/base.apk`.

## Initial APK evidence
- APK size: approximately 13.72 MiB.
- DEX files: `classes.dex`, `classes2.dex`.
- Namespace indicators: `com.pro.cricztv`.
- Activity indicators: SplashActivity, MainActivity, PlayerActivity, LandscapeActivity, TvActivity.
- Media indicators: AndroidX Media3 / ExoPlayer, HLS and DASH sources, PlayerView.
- Firebase indicators: Analytics, Messaging, Remote Config, Installations.
- Native libraries for Android ARM64 and ARM32; no Windows x64 native binaries were observed.

These are static indicators, not complete behavioral analysis. See `analysis/INITIAL_FINDINGS.md`.

## Reverse-engineering tools
- [REA](https://github.com/morluto/rea) — agent-assisted investigation.
- [Apktool](https://github.com/iBotPeaches/Apktool) — Android resources and Smali.
- [JADX](https://github.com/skylot/jadx) — DEX decompilation.

Apktool does not convert an APK into a Windows app; the Windows application must be separately implemented.

## Windows setup
Requirements: Windows 11 x64, .NET 8 SDK, Visual Studio 2022 with .NET desktop development, Java and the analysis tools.

PowerShell:
```powershell
Set-ExecutionPolicy -Scope Process Bypass
.\tools\decode-apk.ps1
```
Set `APKTOOL_JAR` and `JADX_BIN` to the relevant tool paths.

## Native application starter
The initial shell is WPF targeting `net8.0-windows`. No Android runtime, emulator, ADB or APK launching is used.

Build:
```powershell
dotnet restore .\src\CricZTV.Windows\CricZTV.Windows.csproj
dotnet publish .\src\CricZTV.Windows\CricZTV.Windows.csproj -c Release -r win-x64 --self-contained true
```

The current UI is a preview shell and **not yet feature-complete**. Backend endpoints, credentials, media sources and DRM behavior must be verified, not guessed or bypassed.
