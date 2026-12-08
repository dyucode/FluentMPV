<div align="center">

# FluentMPV

### The modern, native Windows 11 video player — inspired by IINA, powered by `libmpv`

[![Release](https://img.shields.io/badge/Release-v1.1.0-FFB547?style=flat-square)](https://github.com/dyucode/FluentMPV/releases/tag/v1.1.0)
[![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-0078D4?style=flat-square&logo=windows11&logoColor=white)](https://github.com/dyucode/FluentMPV)
[![Framework](https://img.shields.io/badge/UI-WinUI%203%20%2F%20Fluent%20Design-6366F1?style=flat-square)](https://learn.microsoft.com/windows/apps/winui/winui3/)
[![Engine](https://img.shields.io/badge/Engine-libmpv%20%2B%20Zero--Copy%20GPU-8B5CF6?style=flat-square)](https://mpv.io/)
[![Runtime](https://img.shields.io/badge/.NET-8.0-512BD4?style=flat-square&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Static Analysis](https://img.shields.io/badge/Roslyn%20Analyzers-0%20Warnings-10B981?style=flat-square)](#)
[![Zero Ads](https://img.shields.io/badge/Ads%20%26%20Telemetry-Zero%20%E2%80%94%20Forever%20Free-22C55E?style=flat-square)](#)

**100% Ad-Free · Zero Telemetry · Native Win11 Library Hero UI · Floating Frosted-Glass Stats · SMB/WebDAV/Emby Direct Play · Out-of-the-Box 4K HDR**

</div>

---

## Preview

<div align="center">
  <img src="assets/welcome.png" alt="FluentMPV v1.1.0 Library Hero Welcome Screen" width="49%" />
  <img src="assets/playback.png" alt="FluentMPV v1.1.0 4K HDR Playback with Floating Translucent Stats for Nerds" width="49%" />
  <br />
  <img src="assets/network.png" alt="FluentMPV v1.1.0 Modern Two-Pane Network Media Library (SMB, WebDAV, Emby, Jellyfin)" width="98.5%" />
</div>

> *Top Left: **v1.1.0 Library Hero Welcome Screen** — full-bleed cinema backdrop refracting through an ultra-translucent frosted-glass shelf for Recent Playback & Sources. Top Right: **4K HDR BluRay REMUX** playback with floating translucent **Stats for Nerds (`I`)** & Acrylic bottom capsule. Bottom: **Redesigned Network Media Library (`Ctrl+L`)** with SMB auto-share discovery, breadcrumbs, search/sort, poster grid & auto-queue.*

---

## ✨ What's New in v1.1.0 (Release Spotlight)

- **🎬 Full-Bleed Cinema Hero Welcome Screen**: Continue watching from a full-window cinema backdrop with a floating ultra-translucent frosted-glass shelf for Recent Playback cards, progress indicators, and one-click Media Sources — transitioning into video with a smooth `260ms` GPU-accelerated Cinema Dimming fade.
- **📊 Floating Translucent Stats for Nerds (`I`)**: Redesigned YouTube-density telemetry overlay in ultra-translucent frosted glass with bold headers, live bitrate / read-activity / buffer health graphs, drag-to-reposition, and instant `×` / `I` / `Esc` dismissal.
- **🌐 Modern Network Media Library (`Ctrl+L`)**: Complete Infuse-inspired two-pane redesign:
  - **Zero-Typing SMB / LAN**: Enter a hostname or IP (e.g. `danielyu`) to auto-discover shares via Win32 `NetShareEnum`, or pick a shared folder directly with the native Windows Folder Picker — with automatic `WNetAddConnection2` credential mounting.
  - **Emby / Jellyfin Login + Poster Wall**: Sign in directly with Username + Password (or API Key), view real server posters in Grid view, and stream losslessly (`static=true`, zero transcoding).
  - **Clickable Breadcrumbs, Instant Search, Sort & Auto-Queue**: Navigate deep NAS folders effortlessly, pin favorite folders to Home, and automatically queue sibling episodes when starting playback.
- **🎨 Win11 Native Typography, Custom Accent & Standalone About**: Pure `Segoe UI Variable Display/Text` + `Microsoft YaHei UI` integer type ramp (`12/14/20/28/42`), custom accent color presets + Hex picker, seamless 1-click PiP return button, and a dedicated About dialog inside Settings.
- **🔒 Windows DPAPI Credential Encryption & 0-Warning Codebase**: All saved NAS / WebDAV / Emby passwords and tokens in `servers.json` are encrypted at rest via Windows DPAPI (`CryptProtectData`), with `.editorconfig` + Roslyn `latest-recommended` static analysis enforced at **0 warnings** and **33/33** regression tests passing.

> **Pure & Respectful Software Guarantee**: **FluentMPV** contains **zero ads**, **zero pop-ups**, **zero telemetry/tracking**, and **zero bundled software** — completely free and open source, forever.

---

## Why FluentMPV?

macOS has **IINA** — a gorgeous, native, modern video player built on `libmpv`. Windows users have long been stuck choosing between:
- **Legacy players** with dated Win7-era UIs, maze-like menus, ads, or complex `madVR` setup
- **Raw `mpv`** requiring manual config files and Lua script tinkering
- **Modern wrappers** backed by weaker decoding/subtitle engines

**FluentMPV** brings the best of both worlds natively to Windows 11:

| | FluentMPV | Traditional Players | Raw `mpv` |
| :--- | :---: | :---: | :---: |
| **Native Windows 11 Fluent / Acrylic UI** | ✅ Built-in | ❌ Dated / Skinned | ❌ Scripted OSC |
| **Zero-Config 4K HDR & Tone-Mapping** | ✅ `libmpv` Native | ⚠️ Needs `madVR` | ✅ Manual config |
| **Zero-Copy Glass Controls Over Video** | ✅ `SwapChainPanel` | ⚠️ Win32 Overlays | ⚠️ Canvas only |
| **Ad-Free, Clean & Open Source** | ✅ GPL-3.0 | ❌ Often closed/ads | ✅ GPL/LGPL |
| **Subtitles (ASS/SSA, Fuzzy Auto-Load)** | ✅ Native | ✅ Good | ✅ Native |

---

## Features

- **Persistent Shared-Texture GPU Bridge (`WGL_NV_DX_interop2` + D3D11 `CopyResource`)**: Renders `libmpv`'s OpenGL framebuffer into a persistent shared D3D11 texture with zero per-frame handle churn, zero per-frame heap allocations, an auto-sleeping VSync loop (~0.2% idle CPU), and ReadyToRun AOT startup (`~190ms` window activation).
- **Instant Seekbar Hover Thumbnail Previews**: Dedicated low-priority background `libmpv` software worker decodes crisp `224×126` hover video thumbnails with an in-memory LRU cache — smooth IINA/YouTube-style scrubbing with zero impact on main GPU playback.
- **Built-in One-Click GLSL Shaders & Visual Presets**: Toggle built-in `Anime Crisp LineArt`, `Cinema Adaptive Sharpen (CAS)`, and `HDR Micro-Contrast Clarity` GLSL shaders live, alongside 5 visual presets, aspect ratios, rotation, Color EQ, and live GPU/CPU decoder switching (`Auto` / `Force GPU` / `Force CPU`).
- **Dual Subtitles & Visual Subtitle Styling**: Display primary + secondary subtitles simultaneously (`secondary-sid`), drag & drop `.srt`/`.ass`/`.vtt` files, fine-tune delay (`±0.1s`), and customize font family, size, vertical position, and color live.
- **Mini Music Mode (Pure Audio)**: Automatically presents a frosted-glass album card with live audio metadata (`FLAC · 96 kHz · Stereo`) when playing `.mp3`/`.flac`/`.wav`/`.opus` files instead of a blank black screen.
- **Direct NAS & Media Server Streaming (`Ctrl+L`)**: Built-in browser for **WebDAV** (Alist / Nextcloud / Synology), **Emby / Jellyfin** (lossless `static=true` direct stream — zero server transcoding), and **SMB / LAN shares** with local server bookmarks.
- **Optional Modular Subtitle Extension & Zero-Telemetry Updater**: Plug in any external local CLI subtitle generator (e.g. `whisper.cpp` / `faster-whisper`) via Settings without bloating the player core, plus a strictly manual on-demand GitHub Releases update checker.
- **Modern Settings & Native OS Polish**: Persistent JSON settings (`Ctrl+,`), Single-Instance window reuse (`<5ms` Named Pipe), Display Sleep Inhibition, Cursor Auto-Hide, Picture-in-Picture (`CompactOverlay`, `P`), Right-Click Context Menu, Windows 11 SMTC media keys, YouTube-style **Stats for Nerds (`I`)**, and a hidden **Crash Black-Box Debug Mode (`Ctrl+Shift+D`)**.

---

## Architecture

```text
  [ Video File / Stream / Drag & Drop ]
                    │
                    ▼
          libmpv (FFmpeg + hwdec)
                    │  mpv_render_context (OpenGL FBO)
                    ▼
        WGL_NV_DX_interop2 (Zero-Copy)
                    │  Direct3D 11 IDXGISwapChain1
                    ▼
      WinUI 3 SwapChainPanel (High-DPI)
                    │  DirectComposition
                    ▼
  [ Floating Acrylic OSC · Glass Drawer · OSD Pills ]
```

---

## Quick Start

### Option 1: Windows Installer (Recommended)
Download **`FluentMPV-Setup-x64.exe`** from [Releases](https://github.com/dyucode/FluentMPV/releases) — completely self-contained (includes `.NET 8`, `Windows App SDK`, and `libmpv-2.dll`), no prerequisites required:
- Installs cleanly per-user (no admin required) or system-wide with proper Start Menu & Uninstall support.
- Automatically registers **24 media formats** (`.mp4`, `.mkv`, `.mov`, `.webm`, `.avi`, `.ts`, `.flv`, `.mp3`, `.flac`, etc.) with Windows 11 **Default Apps** and Explorer's **Open with** menu.
- Click **"Set as Windows Default Video Player"** inside FluentMPV (or open **Windows Settings → Apps → Default apps → FluentMPV**) to make it your default player in one click.

### Option 2: Build & Package from Source
- **Prerequisites**: Windows 11 (x64) + [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (+ [Inno Setup 6/7](https://jrsoftware.org/isinfo.php) to build the `.exe` installer)

```powershell
# 1. Clone the repository
git clone https://github.com/dyucode/FluentMPV.git
cd FluentMPV

# 2. Download the latest win-x64 libmpv-2.dll
.\scripts\fetch-libmpv.ps1

# 3. Build & launch directly
dotnet run --project src\WinUIMpvPlayer\WinUIMpvPlayer.csproj -c Release -r win-x64

# 4. (Optional) Build self-contained Windows Installer (dist\FluentMPV-Setup-1.0.0-x64.exe)
.\scripts\build-installer.ps1
```

---

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Space` | Play / Pause |
| `←` / `→` | Seek `-5s` / `+5s` (hold `Shift` for `±30s`) |
| `↑` / `↓` or Mouse Wheel | Adjust Volume `±5%` (0%–150%) |
| `M` | Toggle Mute |
| `F` / `Enter` / Double-Click | Toggle Fullscreen |
| `P` | Toggle Picture-in-Picture Mini Player (`CompactOverlay`) |
| `I` | Toggle YouTube-style **Stats for Nerds** HUD |
| `Ctrl+,` | Open FluentMPV Settings |
| `Ctrl+Shift+D` | Toggle Hidden Developer Debug Mode & Crash Black-Box |
| `Esc` | Close Settings / Drawer / Exit PiP or Fullscreen |
| `,` / `.` | Frame Step Backward / Forward |
| `[` / `]` / `Backspace` | Decrease / Increase / Reset Speed (`1.0x`) |
| `S` | Save Screenshot (`Pictures\FluentMPV`) |
| `Ctrl+O` / `Ctrl+U` / `Ctrl+L` | Open Local File / Network Stream URL / NAS & Emby Library |

---

## Roadmap

We are committed to keeping **FluentMPV** ultra-lightweight while adding the highest-impact features requested by Windows media enthusiasts:

- [x] Zero-copy `libmpv` + WinUI 3 `SwapChainPanel` rendering
- [x] IINA-inspired floating Acrylic OSC, glass drawer, OSD feedback pills & drag-and-drop
- [x] **Windows 11 Self-Contained Installer & Default App Registration** (24 media formats)
- [x] **Auto-Resume & Continue Watching History** (remember exact timestamps per file)
- [x] **Auto-Folder Playlist** (Windows natural sort — `EP2` before `EP10` — auto-queued from sibling files)
- [x] **One-Click Visual Presets & Video Equalizer** (Cinema HDR BT.2390, Anime Crisp, Vivid, Aspect Ratio, Rotate, Color EQ)
- [x] **Native OS Polish (`v0.3`)**: Single-Instance window reuse, Display Sleep Inhibition, Cursor Auto-Hide, Picture-in-Picture (`CompactOverlay`), Right-Click Context Menu, Windows 11 SMTC, GPU/CPU Decoder Switcher, Stats for Nerds (`I`), and Hidden Debug Crash Black-Box
- [x] **Instant Seekbar Thumbnail Previews (`v0.5`)** (dedicated async `libmpv` SW worker + LRU cache)
- [x] **Dual Subtitles & Custom Subtitle Styling (`v0.5`)** (secondary track + font, size, color, position)
- [x] **Built-in One-Click GLSL Shaders, Mini Music Mode & Persistent Settings (`v0.5`)**
- [x] **Direct NAS & Cloud Streaming (`v1.0`)** (WebDAV / SMB / Emby / Jellyfin lossless direct playback)
- [x] **Optional Modular AI Subtitle Plugin Hook & Zero-Telemetry Update Checker (`v1.0`)**
- [x] **Code Signing (SignPath CI) & `winget` Manifest Automation (`v1.0`)** (see [docs/RELEASE_AND_SIGNING.md](docs/RELEASE_AND_SIGNING.md))

---

## Contributing

Contributions, bug reports, feature requests, and shader/UI PRs are warmly welcome!  
If you like the vision of bringing an **IINA-grade native media player to Windows 11**, please consider giving the repo a ⭐!

## License

Licensed under the [GNU General Public License v3.0](LICENSE).
