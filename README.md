<div align="center">

<img src="src/LukaDownloader.App/Assets/luka.png" width="96" alt="Luka Downloader Logo" />

# Luka Downloader

**Fast, modern, open-source multi-connection download manager for Windows**

**مدير تنزيلات سريع وحديث ومفتوح المصدر لنظام ويندوز**

![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6?style=flat-square&logo=windows11)
![.NET](https://img.shields.io/badge/.NET-10%20WPF-512BD4?style=flat-square&logo=dotnet)
![License](https://img.shields.io/badge/License-MIT-22C55E?style=flat-square)
![Languages](https://img.shields.io/badge/UI-8%20Languages%20%7C%20RTL-38BDF8?style=flat-square)

</div>

---

## ✨ Features / المزايا

| Feature | Details | الميزة |
|---|---|---|
| **Multi-Connection Engine** | Splits HTTP/HTTPS files up to **32 parallel connections** with dynamic work-stealing and live per-segment progress visualization | تقسيم الملفات حتى **32 اتصالاً متوازياً** مع عرض مرئي للأجزاء |
| **Pause & Resume** | Exact byte-offset resume persisted atomically to disk, plus **Refresh Download Link** for expired URLs | إيقاف واستئناف دقيق مع ميزة تحديث الروابط المنتهية |
| **Video, Audio & Playlists** | Built-in `yt-dlp` + `FFmpeg` manager: quality selection, audio extraction (`mp3`/`m4a`/`opus`/`flac`), subtitles, thumbnails, playlists, and clip trimming | تنزيل الفيديو والصوت وقوائم التشغيل وقص المقاطع |
| **HLS / M3U8 Streams** | Native M3U8 master/media playlist parser with AES-128 decryption and concurrent segment downloads | دعم مباشر لبثوث HLS / M3U8 مع فك تشفير AES-128 |
| **FTP / FTPS** | Powered by `FluentFTP` with credentials and resume support | دعم بروتوكولات FTP و FTPS |
| **BitTorrent & Magnet** | Powered by `MonoTorrent` with DHT, Local Peer Discovery, UPnP, selective files, and speed limits | دعم ملفات التورنت وروابط Magnet |
| **Site Grabber** | Crawls webpages (depth 1–3, same-domain & extension filters) to bulk-queue files | ساحب مواقع لجمع الملفات من الصفحات دفعة واحدة |
| **Batch Add & Wildcards** | Expands patterns like `img_[01-20].jpg` and `[a-z]`; imports/exports `.txt`, `.ef2`, `.json` | إضافة جماعية وتوسيع أنماط الروابط واستيراد وتصدير القوائم |
| **Queues & Scheduler** | Multiple queues, concurrency caps, scheduled start/stop times, and post-download Exit/Sleep/Hibernate/Shutdown | قوائم انتظار وجدولة وإيقاف تشغيل الجهاز عند الانتهاء |
| **Speed Limiter & Proxy** | Live global & per-download speed limits; HTTP & SOCKS5 proxy with AES-256-GCM encrypted credentials | تحديد السرعة عالمياً ولكل ملف ودعم البروكسي المشفّر |
| **Checksum Verifier** | Streaming `MD5`, `SHA-1`, `SHA-256`, and `SHA-512` hash calculation & verification | التحقق من سلامة الملفات بالبصمة الرقمية |
| **Browser Extensions** | Chrome/Edge/Brave/Opera (MV3) & Firefox add-on with download interception, video stream sniffing, floating video button, and page grabber | إضافات للمتصفحات لالتقاط التنزيلات والفيديو |
| **8 Languages + RTL** | English, العربية (RTL), Français, Español, Deutsch, Português, Türkçe, Русский | 8 لغات مع دعم كامل للعربية (RTL) |
| **Dark & Light Themes** | Instant runtime theme switching with system detection | وضع داكن وفاتح مع تبديل فوري |
| **Clipboard & Tray** | Smart clipboard URL detection, system tray icon, drag-and-drop, `.torrent` association, autostart | مراقبة الحافظة، أيقونة شريط المهام، السحب والإفلات |

---

## 🏗️ Architecture / هيكل المشروع

```text
luka-downloader/
├─ src/
│  ├─ LukaDownloader.Core/     # Pure .NET 10 download engine (HTTP, FTP, HLS, yt-dlp, Torrent, Grabber, Bridge, Scheduler)
│  └─ LukaDownloader.App/      # Native WPF desktop app (8 languages, Dark/Light themes, Tray, Clipboard, Dialogs)
├─ tests/
│  └─ LukaDownloader.Tests/    # xUnit automated test suite (mock HTTP/HLS/Grabber/Bridge/Crypto/StateStore)
├─ extension/                  # Cross-browser extension (Chrome/Edge/Brave MV3 & Firefox)
├─ installer/                  # Inno Setup 6 per-user installer script (no admin required)
├─ .github/workflows/          # GitHub Actions CI/CD build, test, smoke-test & release workflow
├─ build.ps1 / BUILD.bat       # One-click publish & packaging scripts
└─ LICENSE                     # MIT License
```

---

## 🚀 Building from Source / البناء من الشيفرة المصدرية

Requirements: **.NET 10 SDK** on Windows 10/11 (optional: Inno Setup 6 for `LukaDownloader-Setup-x64.exe`).

```powershell
# Quick build, test, publish & package extensions
.\build.ps1
```

Or double-click **`BUILD.bat`**. Outputs are written to `dist/`:
- `dist/LukaDownloader/` — Self-contained Windows x64 app
- `dist/luka-extension-chrome.zip` — Chromium extension package
- `dist/luka-extension-firefox.xpi` — Firefox add-on package
- `dist/LukaDownloader-Setup-x64.exe` — Per-user installer (when Inno Setup 6 is installed)
- `dist/SHA256SUMS.txt` & `dist/version.json`

---

## 🌐 Browser Extension Setup / تركيب إضافة المتصفح

1. Open **Luka Downloader** → **Browser Setup** and copy your **Bridge Token**.
2. **Chrome / Edge / Brave / Opera**: open `chrome://extensions` (or `edge://extensions`), enable **Developer mode**, click **Load unpacked**, and select the `extension` folder.
3. **Firefox**: open `about:debugging#/runtime/this-firefox`, click **Load Temporary Add-on**, and select `extension/manifest.firefox.json` (or install `luka-extension-firefox.xpi`).
4. Open the extension's **Options**, paste your **Bridge Token**, and click **Test Connection**.

---

## 🔐 Privacy & Network Behavior / الخصوصية والاتصالات

| Component | Behavior |
|---|---|
| **Local Bridge** | Binds exclusively to `127.0.0.1` (default port `9654`). Protected by a random 32-char `X-Luka-Token`. Not reachable from the network. |
| **Stored Secrets** | Proxy passwords and cookies saved in `%APPDATA%\LukaDownloader\` are encrypted locally using **AES-256-GCM**. |
| **Helper Tools** | `yt-dlp.exe` and `ffmpeg.exe` are downloaded only from their official GitHub Releases when requested. |
| **Updates** | Checks `github.com/popking159/luka-downloader/releases/latest` and verifies `SHA256SUMS.txt` before launching an upgrade. |
| **Telemetry** | **None.** Luka Downloader collects and sends zero analytics or usage data. |

---

## 📄 License

Licensed under the **MIT License** — Copyright © 2026 **popking159**. See [LICENSE](LICENSE).
