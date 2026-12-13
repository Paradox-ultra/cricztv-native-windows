# Initial APK Findings

## Scope and confidence
This report is based on APK archive inspection and printable strings recovered from two DEX files. It is not a full decompilation; statements below are limited to visible indicators.

## Package / activity indicators
- `Lcom/pro/cricztv/activities/MainActivity;`
- `Lcom/pro/cricztv/activities/PlayerActivity;`
- `Lcom/pro/cricztv/activities/SplashActivity;`
- `Lcom/pro/cricztv/activities/LandscapeActivity;`
- `Lcom/pro/cricztv/activities/TvActivity;`
- `Lcom/pro/cricztv/app/App;`
- `Lcom/pro/cricztv/firebase/PushService;`
- `Lcom/pro/cricztv/room/db/AppDatabase;`

Likely namespace: `com.pro.cricztv` (confirm via decoded manifest).

## Media indicators
- `androidx.media3.exoplayer.dash.DashMediaSource`
- `androidx.media3.exoplayer.hls.HlsMediaSource`
- `androidx.media3.ui.PlayerView`
- `ExoPlayer:Loader:`

These suggest AndroidX Media3 / ExoPlayer with HLS and DASH support. They do not reveal actual stream URLs, authorization, DRM or supported content.

## Other integrations
Firebase Analytics, Messaging, Remote Config and Installations strings were observed. Their actual use requires code/resource inspection.

## Native code and assets
Android libraries are packaged for `arm64-v8a` and `armeabi-v7a`; no Windows x64 libraries were observed. APK assets include `main_bg.jpg`, `error_ic.jpg`, `ic_group.png`, `ic_help.png`, `ic_update.png`, `ni_ic.jpg`, and `update_ic.jpg`.

## Unverified architecture hypothesis
A splash-to-main flow and dedicated player, landscape and TV activities appear to exist. A local Room database is present. Confirm by examining manifest, layouts, method bodies and navigation code.

## Critical unknowns
1. Manifest package, SDK levels, permissions and intent filters.
2. UI hierarchy, screen layouts and navigation.
3. API base URLs and request/response contracts.
4. Authentication/session/token flow.
5. Catalog/channel data source.
6. HLS/DASH player configuration, headers, DRM and error handling.
7. Firebase configuration and Remote Config keys.
8. Room entities, DAOs and preferences.
9. External service dependencies and availability.

## Next pass
Run Apktool, JADX and REA investigation; record evidence and offsets; produce a feature inventory/API map; implement only verified and authorized behavior natively.
