# CricZ TV (`base.apk`) Reverse-Engineering Findings

## 1. Tools Used

The supplied `base.apk` was analyzed offline on Windows 11 x64 using the required static analysis tools:

| Tool | Version | Purpose |
| --- | --- | --- |
| **REA (`rea-agents`)** | `4.1.0+` (`jadx-headless-mcp 0.8.0`, `rea-elf-notes`, `rea-elf-dependencies`, `rea-apktool`) | APK metadata, class search (`search-android-classes`), JNI binding analysis (`inspect-android-jni-bindings`), resource/string projection (`decode-android-resources`), and native ELF inspection (`inspect-elf-notes`, `inspect-elf-dependencies`). |
| **Apktool** | `v3.0.3` | Decoded `AndroidManifest.xml`, `res/layout/*.xml`, `res/menu/*.xml`, `res/values/*.xml`, `res/xml/remote_config_defaults.xml`, `res/drawable*`, `res/font/`, `res/raw/`, `assets/`, and `lib/` binaries. |
| **JADX** | `v1.5.7` | Decompiled Dalvik bytecode (`classes.dex`, `classes2.dex`) into Java source for package/activity/fragment/model/service analysis. |
| **Eclipse Temurin JDK** | `21.0.13.1+2-LTS` | Java runtime powering Apktool, JADX, and REA's JADX bridge. |

---

## 2. APK Identity & Manifest (`AndroidManifest.xml`)

- **Package Name:** `com.pro.cricztv`
- **App Label:** `CricZ TV`
- **Version:** `7.0` (`versionCode: 7`)
- **SDK Levels:** `minSdkVersion: 23`, `targetSdkVersion: 36`, `compileSdkVersion: 36`
- **SHA-256 (`base.apk`):** `c758e76ad24c8ffd0e324457cc64a449340d7864ebfcc080a957c531928acd4b` (14,382,442 bytes)
- **Supported Form Factors:** Mobile touch (`touchscreen` optional), Android TV (`android.software.leanback` optional + `LEANBACK_LAUNCHER`), Picture-in-Picture (`supportsPictureInPicture="true"`), and Floating System Overlay (`SYSTEM_ALERT_WINDOW`).

### Declared Components

- **Application Class:** `com.pro.cricztv.app.App` (extends `bin.mt.signature.KillerApplication`)
- **Activities:**
  - `com.pro.cricztv.activities.SplashActivity` (`MAIN`, `LAUNCHER`, `LEANBACK_LAUNCHER`)
  - `com.pro.cricztv.activities.MainActivity`
  - `com.pro.cricztv.activities.TvActivity`
  - `com.pro.cricztv.activities.LandscapeActivity` (`screenOrientation="sensorLandscape"`)
  - `com.pro.cricztv.activities.PlayerActivity` (`singleTask`, `resizeableActivity="true"`, `supportsPictureInPicture="true"`)
  - `mxapk`
- **Services:**
  - `com.pro.cricztv.services.FloatingPlayer` (`foregroundServiceType="mediaPlayback"`)
  - `com.pro.cricztv.firebase.PushService` (`com.google.firebase.MESSAGING_EVENT`)
- **Providers & Receivers:**
  - `androidx.core.content.FileProvider` (`com.pro.cricztv.provider`)
  - `com.google.firebase.provider.FirebaseInitProvider`
  - `androidx.startup.InitializationProvider`
  - `com.google.android.gms.measurement.AppMeasurementReceiver` / `Service` / `JobService`
  - `com.google.firebase.iid.FirebaseInstanceIdReceiver`

---

## 3. Native Libraries (`.so`) & Code Protection

Decoded under `lib/arm64-v8a/` and `lib/armeabi-v7a/`:

| Binary | Role | Notes |
| --- | --- | --- |
| `libaarvik.so` | SckitVMP virtualization & string decryption (`noxid.fox.sckit.VMPPBridge`) | `445,968` bytes (`arm64-v8a`), ELF64 AArch64, NDK r24, Android API 24. Executes virtualized DEX methods (`VMPPBridge.invoke(id, args)`) and encrypted string lookups (`VMPPBridge.decryptString(id)`) backed by `assets/mxapk` (`1,467,721` bytes, `SckitVMP` header). |
| `libdav1dJNI.so` | Media3/ExoPlayer AV1 decoder | Software AV1 decoding via dav1d. |
| `libffmpegJNI.so` | Media3/ExoPlayer FFmpeg extension | Extended audio/video codec decoding. |
| `libdatastore_shared_counter.so` | AndroidX DataStore | Native atomic counter for DataStore. |
| `libtoolChecker.so` | RootBeer root detection | Checked in `yb/b.java`. |

### Impact of `VMPPBridge` / `libaarvik.so` on Static Recovery

- Core lifecycle entrypoints (`App.onCreate`, `SplashActivity.onCreate/v/w/x/y`, `MainActivity.onCreate/y`, `PlayerActivity.onCreate/z/C/D/F`, `TvActivity.onCreate/w`, `PushService.c`) and encrypted string keys (`api_host`, backend JSON endpoint paths, signing helpers `cc.a.B`/`cc.a.t`) are virtualized inside `assets/mxapk` and interpreted at runtime by `libaarvik.so`.
- UI layouts, drawables, fonts, colors, menus, data models (`wb.*`), fragments (`ub.*`), adapters (`pb.*`, `h4.m`, `i9.l`), Room schema (`AppDatabase_Impl`, `ac/a.java`), M3U/header utilities (`cc/a.java`), and player/floating-window logic (`PlayerActivity`, `bc/j.java`, `bc/k.java`, `FloatingPlayer`) remain readable in DEX and XML.

---

## 4. Network Endpoints, Remote Config & Payload Encryption

From `res/xml/remote_config_defaults.xml`, `com/google/android/gms/internal/measurement/o4.java`, `yb/a.java`, `cc/a.java`, and `ub/k.java`:

- **Firebase Project:** `cricz-tv` (`google_storage_bucket: cricz-tv.firebasestorage.app`)
- **Remote Config Defaults (`remote_config_defaults.xml`):**
  - `api_url`: `https://hshshebegge.store/` (offline fallback XML value)
  - `telegram_url`: `https://t.me/abbasitvteam`
  - `web_url`: `https://cricztv.live`
- **Live Firebase Remote Config (`templateVersion: 90`):**
  - `api_url`: `https://sueugeuisjetegejeid.shop/`
  - `telegram_url`: `https://t.me/cricztvapp`
  - `web_url`: `https://cricztv.site`
- **Active Backend Endpoints (`https://sueugeuisjetegejeid.shop/`):**
  - `app.txt` — Global runtime config (`sports_slug`, `telegram_url`, `web_url`, `download_url`, `cric_live_url`, `foot_live_url`, `message`, `player_text`)
  - `event_cats.txt` — Sport icon URL dictionary
  - `events.txt` — Live/upcoming/finished events (`"event"` nested JSON string, `"links": "pro/....txt"`, `"link_names"` array of `{name, tag, colorCode}`)
  - `categories.txt` — Channel/playlist categories (`"cat"` nested JSON string, `"api"`, `"type": "m3u" | "custom"`, `"visible"`)
  - `highlights.txt` — Match highlights (`"highlight"` nested JSON string, `"links": "prohighighlts/....txt"`)
  - `channels/*.txt` (including `sports_slug`) — Channel grids (`"channel"` nested JSON string, `"is_playlist"`, `"links"`)
  - `pro/*.txt` & `prohighighlts/*.txt` — Stream link arrays (`name`, `link`, `scheme`, `api`, `tokenApi`, `linkTag`, `colorHex`)
- **Envelope Encryption (`o4.n` + `yb.a.b`):**
  - Backend `.txt` endpoints return an obfuscated Base64 string encoding an AES-128-CBC (PKCS7) ciphertext:
    1. Reverse character substitution (`fFgGjJkKaApPbBmMoOzZeEnNcCdDrRqQtTvVuUxXhHiIwWyYlLsS` -> `aAbBcCdDeEfFgGhHiIjJkKlLmMnNoOpPqQrRsStTuUvVwWxXyYzZ`)
    2. Base64 decode -> AES-128-CBC decrypt (`PKCS7`)
- **Stream Header Protocol (`cc.a.g`, `cc.a.u`, `ub.g`):**
  - Stream and playlist URLs support pipe-delimited HTTP headers (`|...` or `?|...`):
    `<baseUrl>?|Cookie=<val>&Origin=<val>&Referer=<val>&User-Agent=<val>`
  - Responses ending in `*gzip` are manually GZip-decompressed (`t1.c.q`).

---

## 5. Local Storage & Database

- **SQLite Room Database (`AppDatabase_Impl`, `ac/a.java`):**
  - `fav_channels`: Saved favourite channels.
  - `ns_data`: Saved Network Stream configurations (URL, Cookie, Referer, Origin, User-Agent, DRM).
  - Third Room table (`VMPPBridge.decryptString(5372)`): 7-column cache/history table.
- **SharedPreferences (`cc.a.j`):**
  - `api_host`, `is_tv`, `play_list` (string set formatted as `title*urlOrPath*username*password`), `tv_external_ad_enabled`, `external_ad_enabled`, `external_ad_url`, `external_ad_repeat_after`, floating player enable/count (`multi_floatings`: Disable, TWO, THREE, FOUR, FIVE (MAX)).

---

## 6. UI Hierarchy, Theme & Visual Assets

- **Color Palette (`res/values/colors.xml`):**
  - Primary Accent (`app_color` / `deep_aqua` / `stroke_color`): `#08C7D6`
  - Launcher Accent (`launcher_color`): `#007C91`
  - Backgrounds (`black`, `dark`, `black_90`, `toolbar_color`): `#000000`, `#121212`, `#1A1A1A`, `#212121`
  - Secondary Surfaces (`jet_black`, `charcoal`, `aresnic`): `#343434`, `#36454F`, `#434343`
  - Text (`white`, `light_white`, `gray_77`, `gray_40`, `gray_60`): `#FFFFFF`, `#E8E8E8`, `#C4C4C4`, `#999999`, `#666666`
  - Highlights (`red`, `sandstrom`): `#FF0000`, `#ECD540`
- **Fonts (`res/font/`):** `alata_regular.ttf` (drawer/UI labels), `roboto_medium_numbers.ttf` (player timestamps).
- **Screens & Navigation:**
  - `SplashActivity` (`activity_splash.xml` + `layout_error.xml`)
  - `MainActivity` (`activity_main.xml`): `DrawerLayout` + `Toolbar` (`menu_buttons.xml`: Favourite, Refresh, Search) + `BottomNavigationView` (`menu_bottom_nav.xml`: Sports, Live Events, Categories) + `NavigationView` (`menu_nav.xml`: Network Stream, Playlists, Highlights, Floating Player, Force Low Quality, Cricket Score, Football Score, Telegram, Website, Exit).
  - `ub.k` (`fragment_event.xml`): Sport filter badges + `All/Live/Upcoming/Finished` chips + countdown/elapsed timers (`cc.b`).
  - `ub.c` (`fragment_category.xml`) & `ub.g` (`fragment_channel.xml`): Category grid -> Channel grid with `TabLayout` groups and searchable `Choose` dialog (`dialog_choose.xml`).
  - `ub.s` (`fragment_playlist.xml` + `menu_playlist.xml` + `dialog_add_playlist.xml`): Xtream Codes, Add From URL, Pick Playlist File, Edit/Delete.
  - `ub.q` (`fragment_ns.xml`): Stream URL, Cookie, Referer, Origin, DRM License, User-Agent presets (`Chrome(PC)`, `IE(PC)`, `Firefox(PC)`, etc.), DRM type (`ClearKey`, `Widevine`, `PlayReady`).
  - `ub.l` (`fragment_favorite.xml`): Favourite channels grid.
  - `ub.n` (`fragment_highlights.xml`): Match highlights list.
  - `PlayerActivity` (`activity_player.xml` + `player_controller.xml`): Media3/ExoPlayer with resize modes (`Fill`, `Fit`, `Crop`), PiP / Floating Player, seek/FFWD/REW, lock controls, track selection (`dialog_video_set` / `track_selection_dialog.xml`), multi-link selector (`dialog_links.xml`), match flags, marquee banner, and related channels (`ub.o`).
