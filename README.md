# CricZ TV — Native Windows 11 x64 Reconstruction

A genuine native Windows 11 x64 desktop reconstruction of the **CricZ TV (`com.pro.cricztv` v7.0)** Android application, built from static reverse-engineering of `base.apk` using **REA**, **Apktool**, and **JADX**.

> **Important:** This is a native .NET 8 WPF + LibVLC Windows x64 application—**not** an Android emulator, Android subsystem, APK launcher, or WebView wrapper.

---

## Key Features Reconstructed

- **Original CricZ TV Visual Identity:** `#08C7D6` cyan accent, `#121212`/`#1A1A1A`/`#212121` dark surfaces, extracted `icon.jpg`, `alata_regular.ttf` & `roboto_medium_numbers.ttf` fonts, and exact SVG vector icons from the APK.
- **Splash & Honest Backend Diagnostics:** Probes the configured API host (`https://hshshebegge.store/` by default) on startup and offers **Retry**, **Continue in Local / IPTV Mode**, **Website**, and **Telegram** when the remote backend is unreachable.
- **Navigation Shell:** Collapsible sidebar drawer, top toolbar (`Favourite Channels`, `Refresh`, `Search..`), and 3-tab bottom bar (`Sports`, `Live Events`, `Categories`).
- **Playlists / IPTV:** Full support for **M3U/M3U8 URLs**, **Local M3U/M3U8 Files**, and **Xtream Codes (`player_api.php`)**, with Edit/Delete, group-title tabs, searchable **Choose** group dialog, and channel search.
- **Network Stream Player:** Supports custom **Cookie**, **Referer**, **Origin**, **User-Agent** presets (`Chrome(PC)`, `IE(PC)`, `Firefox(PC)`, `Chrome(Android)`, `Dalvik`, `VLC`, `Custom`), and local SQLite history (`ns_data`), backed by an internal loopback HTTP header proxy (`127.0.0.1`).
- **Favourite Channels:** Persistent local SQLite storage (`fav_channels`) with one-click star toggling.
- **Native Windows Media Player (`LibVLC` x64):**
  - Supports HLS (`.m3u8`), MPEG-DASH (`.mpd`), MPEG-TS (`.ts`), MP4, MKV, AV1, HEVC, and H.264.
  - Full-screen playback (`F` / `F11` / double-click), Seek, ±10s Rewind/Fast-Forward, Mute/Volume slider, Lock Controls (`L`), Resize modes (`Fit`, `Fill`, `Crop`), Audio/Subtitle/Speed track dialog, and **Force Low Quality (`<= 480p`)**.
  - **Floating / PiP Player:** Borderless always-on-top draggable mini-player (supports up to **5 simultaneous floating windows** matching `FloatingPlayer.java`).
- **Custom Compatible Feeds:** Configure a custom `api_host` or JSON feed URL in **Backend / Feed Settings** to populate Live Events (with real-time countdown/elapsed timers and `All/Live/Upcoming/Finished` chips), Categories, and Highlights.

---

## Documentation

- [Reverse-Engineering Findings](docs/REVERSE_ENGINEERING.md)
- [Architecture & Feature Parity Matrix](docs/ARCHITECTURE.md)
- [Build, Testing & Packaging Guide](docs/BUILD_AND_TEST.md)

---

## Honest Limitations & Backend Status

- The original APK protects proprietary API endpoint paths and string secrets inside `libaarvik.so` (`noxid.fox.sckit.VMPPBridge`) + `assets/mxapk` (`SckitVMP`), and the default remote config endpoints (`https://hshshebegge.store/`, `https://cricztv.live/`) time out as offline.
- No channel lists, events, or stream URLs are fabricated or hardcoded. All video playback uses legitimate user-supplied M3U/M3U8 playlists, Xtream Codes servers, Network Streams, or a user-configured compatible JSON feed.
- Commercial DRM bypass (Widevine/PlayReady) is not implemented.
