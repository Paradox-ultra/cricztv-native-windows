# Initial APK Findings

## Scope and confidence

This report is based on ZIP/APK structure inspection and printable strings recovered from two DEX files. It is not a full decompilation.

## Package identity indicators

DEX strings include:
- `Lcom/pro/cricztv/activities/MainActivity;`
- `Lcom/pro/cricztv/activities/PlayerActivity;`
- `Lcom/pro/cricztv/activities/SplashActivity;`
- `Lcom/pro/cricztv/activities/LandscapeActivity;`
- `Lcom/pro/cricztv/activities/TvActivity;`
- `Lcom/pro/cricztv/app/App;`
- `Lcom/pro/cricztv/firebase/PushService;`
- `Lcom/pro/cricztv/room/db/AppDatabase;`

Likely package namespace: `com.pro.cricztv` (confirm against decoded manifest).

## Media stack indicators

Strings include AndroidX Media3 ExoPlayer DASH/HLS media sources and `PlayerView`, indicating AndroidX Media3 playback integration. This does not reveal stream URLs, authorization, DRM configuration or supported content.

## Other integrations

Firebase Analytics, Messaging, Remote Config and Installations strings are present. Actual use must be confirmed in decompiled code/resources.

## Native libraries

Android `.so` files are under `lib/arm64-v8a/` and `lib/armeabi-v7a/`. No Windows x64 binaries were observed.

## Assets

APK assets include `main_bg.jpg`, `error_ic.jpg`, `ic_group.png`, `ic_help.png`, `ic_update.png`, `ni_ic.jpg` and `update_ic.jpg`. Reuse is subject to rights.

## Architecture hypothesis (unverified)

The activity names suggest splash/main/player/landscape/TV flows. A Room database class is present. Inspect manifest, method bodies, layouts and navigation before implementing parity.

## Critical unknowns

1. Manifest package, SDK levels, permissions, exported components and intent filters.
2. Actual UI hierarchy and navigation.
3. API base URLs and request/response schemas.
4. Authentication/session flow.
5. Catalog/channel data source.
6. HLS/DASH configuration, headers, DRM and errors.
7. Firebase configuration and remote config.
8. Room entities, DAO methods and preferences.
9. External service dependencies and availability.

## Next pass

Decode with Apktool, decompile with JADX, investigate flows with REA, produce an evidence-backed feature/API map, then implement authorized functionality natively.