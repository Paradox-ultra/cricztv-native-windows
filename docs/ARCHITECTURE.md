# Architecture & Feature Reconstruction

## 1. Windows 11 x64 Technology Selection

The reconstructed application is built as a **genuine native Windows 11 x64 desktop application** using:

- **.NET 8 (`net8.0-windows`, `win-x64`) + WPF (Windows Presentation Foundation):**
  - Native Windows Desktop Window Manager (DWM) + DirectX/MIL UI composition (no Android emulator, no Android Studio, no Electron, no WebView wrapper).
  - Direct keyboard/mouse desktop ergonomics (full-screen `F`/`F11`, `Space` play/pause, `Ctrl+F` search, `F5` refresh, window resize/drag).
- **LibVLCSharp.WPF (`3.9.1`) + VideoLAN.LibVLC.Windows (`3.0.21` x64):**
  - Hardware-accelerated Direct3D11 native video playback matching ExoPlayer + FFmpeg + dav1d capabilities from the APK: HLS (`.m3u8`), MPEG-DASH (`.mpd`), MPEG-TS (`.ts`), MP4, MKV, AV1, HEVC, H.264, adaptive track selection, playback speed, and aspect ratio modes (`Fit`, `Fill`, `Crop`).
- **Loopback HTTP Header Proxy (`LocalHttpHeaderProxy`):**
  - Bound strictly to `127.0.0.1` on an ephemeral port to inject `Cookie`, `Referer`, `Origin`, and `User-Agent` headers into LibVLC HTTP requests and rewrite `.m3u8` segment/variant URIs seamlessly.
- **SQLite (`Microsoft.Data.Sqlite 8.0.11`):**
  - Persistent local database at `%LocalAppData%\CricZTV\cricztv.db` storing `fav_channels`, `ns_data`, `playlists`, and `app_settings`.

---

## 2. Solution Structure

```text
src/
├── CricZTV.sln
├── CricZTV.Core/                  # Platform-neutral .NET 8 core engine
│   ├── Models/                    # AppConfig, CategoryItem, ChannelItem, LiveEventItem, HighlightItem, PlaylistEntry, NetworkStreamRequest, AppSettings
│   ├── Parsers/                   # M3uParser, StreamHeaderParser, JsonFeedParser
│   ├── Services/                  # FeedClient, XtreamClient, LocalHttpHeaderProxy
│   └── Storage/                   # CricZDatabase (SQLite)
├── CricZTV.App/                   # Native Windows 11 x64 WPF application
│   ├── Assets/                    # Extracted icon.jpg, app.ico, alata_regular.ttf, roboto_medium_numbers.ttf, PNG assets
│   ├── Services/                  # PlayerEngineService, ImageLoader
│   ├── Themes/                    # CricZTheme.xaml (#08C7D6 / #121212 / #212121), Icons.xaml (SVG geometries)
│   └── Views/                     # SplashWindow, MainWindow, PlayerWindow, FloatingPlayerWindow, Dialogs/
└── CricZTV.Tests/                 # xUnit automated unit, network proxy, SQLite, LibVLC, and WPF STA UI tests
```

---

## 3. Feature Parity Matrix (Honest Status)

| Feature | Original APK | Native Windows Reconstruction | Status |
| --- | --- | --- | --- |
| Splash Screen & Backend Probe | `SplashActivity` | `SplashWindow` with exact colors/icon, backend check, Retry, Local/IPTV fallback, Website/Telegram links | **Implemented** |
| Visual Identity & Assets | `#08C7D6` / `#121212` / `#212121`, `alata_regular.ttf`, SVG drawables | Exact palette, extracted `icon.jpg`, `alata_regular.ttf`, `roboto_medium_numbers.ttf`, SVG geometries | **Implemented** |
| Navigation Shell | `DrawerLayout` + `Toolbar` + `BottomNavigationView` | Collapsible Sidebar Drawer + Top Toolbar + 3-tab Bottom Navigation (`Sports`, `Live Events`, `Categories`) | **Implemented** |
| Search & Refresh | Toolbar `SearchView` + Refresh | Live search filter (`Ctrl+F`) across active view + Refresh (`F5`) | **Implemented** |
| Playlists / IPTV | M3U URL, Local M3U File, Xtream Codes, Edit/Delete, Group Tabs, Choose Dialog | Full M3U/M3U8 parser, local file picker, Xtream `player_api.php` client, Edit/Delete, Group tabs & Choose dialog | **Implemented** |
| Network Stream | URL, Cookie, Referer, Origin, UA presets + custom, DRM fields, `ns_data` history | Full Network Stream form, `LocalHttpHeaderProxy` header injection, SQLite `ns_data` history | **Implemented (DRM note below)** |
| Favourite Channels | Room `fav_channels` + Star toggle | SQLite `fav_channels` + Star button on channel cards & Favourites view | **Implemented** |
| Video Player & Fullscreen | `PlayerActivity` + `LandscapeActivity` (ExoPlayer) | `PlayerWindow` (LibVLC x64): Play/Pause, Seek, ±10s, Mute/Volume, Lock, Resize (`Fit`/`Fill`/`Crop`), Track/Speed dialog, Fullscreen (`F`/`F11`/double-click), 3x auto-retry | **Implemented** |
| Floating / PiP Player | `FloatingPlayer` service (up to 5 floating overlays) | `FloatingPlayerWindow` (always-on-top, draggable, resizable, up to 5 windows via `Floating Player` settings) | **Implemented** |
| Force Low Quality | `dialog_video_set.xml` | `SettingsDialogsWindow` + `:preferred-resolution=480` option in LibVLC | **Implemented** |
| Live Events / Sports / Categories / Highlights | Fetched from encrypted `api_host` endpoints (`libaarvik.so` / `mxapk`) | Full UI, countdown/elapsed timers, sport badges & chips implemented; compatible JSON feeds load when configured in Backend Settings | **Partially Implemented (Original Backend Offline/Encrypted)** |
| Live Score Web Pages | `ub.x` WebView (`cric_live_url` / `foot_live_url`) | Opens configured score URLs in the user's system browser (no WebView wrapper used) | **Adapted / External Browser** |
| Push Notifications & Ads | Firebase Cloud Messaging (`PushService`), External Ad redirects | Not applicable / omitted (no FCM Android service or intrusive ad redirects on desktop) | **Unavailable / Intentionally Omitted** |
| DRM Widevine/PlayReady License | ExoPlayer `DefaultDrmSessionManager` | ClearKey metadata accepted in UI; commercial Widevine/PlayReady CDM decryption is not bypassed | **Unavailable / Legal & Platform Boundary** |
