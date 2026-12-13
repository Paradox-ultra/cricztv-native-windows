# Build, Testing, and Packaging Instructions

## Prerequisites (Windows 11 x64)

- **.NET 8 SDK** (`8.0.x` or later, e.g. `winget install Microsoft.DotNet.SDK.8`)
- **WiX Toolset v5** (only required to build the `.msi` installer: `dotnet tool install --global wix --version 5.0.2`)

All runtime dependencies (`LibVLCSharp`, `VideoLAN.LibVLC.Windows`, `Microsoft.Data.Sqlite`) restore automatically via NuGet.

---

## Build

```powershell
dotnet build src\CricZTV.sln -c Release
```

## Run Automated Tests

```powershell
dotnet test src\CricZTV.sln -c Release --verbosity normal
```

The test suite (`CricZTV.Tests`) covers:
- Pipe-delimited stream header parsing and MIME detection (`StreamHeaderParser`)
- M3U/M3U8 parsing with `#EXTINF`, `#EXTGRP`, `#EXTVLCOPT` (`M3uParser`)
- Compatible JSON feed parsing and nested object unwrapping (`JsonFeedParser`)
- Live/Upcoming/Finished event lifecycle and countdown formatting (`LiveEventItem`)
- SQLite persistence across sessions (`fav_channels`, `playlists`, `ns_data`, `app_settings`)
- Invalid/missing file & unreachable network error handling (`FeedClient`)
- Loopback HTTP proxy header forwarding and `.m3u8` URI rewriting (`LocalHttpHeaderProxy`)
- Xtream Codes `player_api.php` category & live stream retrieval (`XtreamClient`)
- Real LibVLC initialization, invalid stream error handling, and real loopback media playback (`PlayerEngineService`)
- Windows x64 architecture & STA WPF XAML theme/window/dialog instantiation

## Publish Standalone Windows x64 `.exe`

```powershell
dotnet publish src\CricZTV.App\CricZTV.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:IncludeAllContentForSelfExtract=true -o dist\standalone-win-x64
```

Output executable: `dist\standalone-win-x64\CricZTV.exe`

## Build Windows `.msi` Installer

Publish a non-single-file self-contained folder for clean MSI packaging, then build with WiX:

```powershell
dotnet publish src\CricZTV.App\CricZTV.App.csproj -c Release -r win-x64 --self-contained true -o dist\msi-stage
wix build installer\CricZTV.wxs -arch x64 -d PublishDir="$((Resolve-Path dist\msi-stage).Path)" -d IconPath="$((Resolve-Path src\CricZTV.App\Assets\app.ico).Path)" -o dist\CricZTV-7.0.1-win-x64.msi
```
