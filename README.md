# CricZ TV — Native Windows 11 x64 Reconstruction

A genuine native Windows 11 x64 desktop reconstruction of the **CricZ TV (`com.pro.cricztv` v7.0)** Android application, built from static reverse-engineering of `base.apk` using **REA**, **Apktool**, and **JADX**.

> **Important:** This is a native .NET 8 WPF + LibVLC Windows x64 application—**not** an Android emulator, Android subsystem, APK launcher, or WebView wrapper.

---

## Key Features Reconstructed

- **Original CricZ TV Visual Identity:** `#08C7D6` cyan accent, `#121212`/`#1A1A1A`/`#212121` dark surfaces, extracted `icon.jpg`, `alata_regular.ttf` & `roboto_medium_numbers.ttf` fonts, and exact SVG vector icons from the APK.
- **Live CricZ Backend & Splash Screen:** Connects to the live backend (`https://sueugeuisjetegejeid.shop/app.txt`, recovered via Firebase Remote Config + `o4.n`/`yb.a.b` payload decryption), loads **Live Events**, **Sports** (`sports_slug`), **Categories**, **Highlights**, and multi-server `pro/*.txt` links automatically, with automatic DB migration from the APK's stale XML fallback host (`https://hshshebegge.store/`). Also supports **Retry**, **Continue in Local / IPTV Mode**, **Website**, and **Telegram** if offline.
- **Navigation Shell:** Collapsible sidebar drawer, top toolbar (`Favourite Channels`, `Refresh`, `Search..`), and 3-tab bottom bar (`Sports`, `Live Events`, `Categories`).
- **Playlists / IPTV:** Full support for **M3U/M3U8 URLs**, **Local M3U/M3U8 Files**, and **Xtream Codes (`player_api.php`)**, with Edit/Delete, group-title tabs, searchable **Choose** group dialog, and channel search.
- **Network Stream Player:** Supports custom **Cookie**, **Referer**, **Origin**, **User-Agent** presets (`Chrome(PC)`, `IE(PC)`, `Firefox(PC)`, `Chrome(Android)`, `Dalvik`, `VLC`, `Custom`), and local SQLite history (`ns_data`), backed by an internal loopback HTTP header proxy (`127.0.0.1`).
- **Favourite Channels:** Persistent local SQLite storage (`fav_channels`) with one-click star toggling (works for M3U, Xtream, and Sports channels).
- **Native Windows Media Player (`LibVLC` x64):**
  - Supports HLS (`.m3u8`), MPEG-DASH (`.mpd`), MPEG-TS (`.ts`), MP4, MKV, AV1, HEVC, and H.264, plus in-player server link switching (`LinksControl`).
  - Full-screen playback (`F` / `F11` / double-click), Seek, ±10s Rewind/Fast-Forward, Mute/Volume slider, Lock Controls (`L`), Resize modes (`Fit`, `Fill`, `Crop`), Audio/Subtitle/Speed track dialog, and **Force Low Quality (`<= 480p`)**.
  - **Floating / PiP Player:** Borderless always-on-top draggable mini-player (supports up to **5 simultaneous floating windows** matching `FloatingPlayer.java`).

---

## Documentation

- [Reverse-Engineering Findings](docs/REVERSE_ENGINEERING.md)
- [Architecture & Feature Parity Matrix](docs/ARCHITECTURE.md)
- [Build, Testing & Packaging Guide](docs/BUILD_AND_TEST.md)

---

## Honest Limitations & DRM Status

- No fake channel lists, fake events, or simulated streams are included; all live feeds come from the CricZ backend (`sueugeuisjetegejeid.shop`) or user-configured M3U/Xtream/Network Stream URLs.
- Commercial DRM (Widevine/PlayReady) and MPEG-DASH CENC ClearKey streams (`cenc.mpd`) cannot be decrypted natively by LibVLC 3.x and are honestly reported in the player with a recommendation to switch to another server link (e.g., HLS `.m3u8` / M3U category).
