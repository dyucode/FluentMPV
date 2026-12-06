<div align="center">

# FluentMPV

### The modern, native Windows 11 video player — inspired by IINA, powered by `libmpv`

[![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-0078D4?style=flat-square&logo=windows11&logoColor=white)](https://github.com/dyucode/FluentMPV)
[![Framework](https://img.shields.io/badge/UI-WinUI%203%20%2F%20Fluent%20Design-6366F1?style=flat-square)](https://learn.microsoft.com/windows/apps/winui/winui3/)
[![Engine](https://img.shields.io/badge/Engine-libmpv%20%2B%20Zero--Copy%20GPU-8B5CF6?style=flat-square)](https://mpv.io/)
[![Runtime](https://img.shields.io/badge/.NET-8.0-512BD4?style=flat-square&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![License](https://img.shields.io/badge/License-GPL--3.0-10B981?style=flat-square)](LICENSE)
[![Zero Ads](https://img.shields.io/badge/Ads%20%26%20Telemetry-Zero%20%E2%80%94%20Forever%20Free-22C55E?style=flat-square)](#)

**100% Ad-Free · Zero Telemetry · Zero Bundled Crapware · Zero-Copy GPU Rendering · True Acrylic & Mica Glass UI · Out-of-the-Box 4K HDR**

</div>

---

## Preview

<div align="center">
  <img src="assets/welcome.png" alt="FluentMPV Welcome Screen" width="49%" />
  <img src="assets/playback.png" alt="FluentMPV Floating Acrylic OSC over live video" width="49%" />
</div>

> *Left: Native Windows 11 dark glass welcome screen. Right: Floating Acrylic On-Screen Controller (OSC) & titlebar chrome seamlessly layered over hardware-decoded video via zero-copy `WGL_NV_DX_interop2` + `SwapChainPanel` — zero Win32 airspace clipping.*

> **Pure & Respectful Software Guarantee**: **FluentMPV** contains **zero ads**, **zero pop-ups**, **zero telemetry/tracking**, and **zero bundled software** — completely free and open source under GPL-3.0, forever.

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

- **Zero-Copy GPU Bridge (`WGL_NV_DX_interop2` + Cached Interop Buffers)**: Renders `libmpv`'s OpenGL framebuffer directly into a WinUI 3 Direct3D 11 `SwapChainPanel` with Per-Monitor V2 high-DPI scaling and persistent backbuffer/depth caching (zero per-frame VRAM churn). Native XAML Acrylic blur and animations float seamlessly over 4K 60/120fps video without flicker or airspace bugs.
- **Immersive Borderless Chrome & OS Polish**: Custom transparent titlebar with live video resolution badge (`4K · 3840×2160`), automatic idle chrome & mouse cursor hide after 2.4 seconds, display sleep inhibition during active playback, and `<5ms` Named-Pipe single-instance window reuse when opening files from Explorer.
- **IINA-Inspired Floating Glass OSC & Picture-in-Picture**: Centered translucent Acrylic capsule with timeline scrubbing, volume boost (up to 150%), quick skip (`-10s` / `+30s`), playback speed menu (`0.5x`–`3.0x`), Picture-in-Picture mini player (`CompactOverlay`, `P`), always-on-top pin, and true fullscreen mode.
- **Full Right-Click Context Menu & Windows SMTC**: Right-click anywhere on the video for instant track switching (with live active checkmarks), visual presets, aspect ratios, speed, and PiP. Full Windows 11 `SystemMediaTransportControls` integration supports hardware media keys and Windows Volume Flyout metadata.
- **Glass Side Drawer**: Switch audio & subtitle tracks live, load external `.srt`/`.ass`/`.vtt` subtitles (or drag & drop directly onto the video), fine-tune subtitle delay (`±0.1s`), adjust 5 shader presets & Color EQ, and manage natural-sorted folder playlists.
- **Smart Playback Defaults**: Hardware decoding (`hwdec=auto-safe`), pitch-corrected speed scaling, auto-resume watch history, fuzzy subtitle matching, `keep-open` on EOF, one-key screenshots (`Pictures\FluentMPV`), and `yt-dlp` network stream URL playback.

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

# 4. (Optional) Build self-contained Windows Installer (dist\FluentMPV-Setup-0.3.0-x64.exe)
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
| `Esc` | Close Drawer / Exit PiP or Fullscreen |
| `,` / `.` | Frame Step Backward / Forward |
| `[` / `]` / `Backspace` | Decrease / Increase / Reset Speed (`1.0x`) |
| `S` | Save Screenshot (`Pictures\FluentMPV`) |
| `Ctrl+O` / `Ctrl+U` | Open Local File / Open Network Stream URL |

---

## Roadmap

We are committed to keeping **FluentMPV** ultra-lightweight while adding the highest-impact features requested by Windows media enthusiasts:

- [x] Zero-copy `libmpv` + WinUI 3 `SwapChainPanel` rendering
- [x] IINA-inspired floating Acrylic OSC, glass drawer, OSD feedback pills & drag-and-drop
- [x] **Windows 11 Self-Contained Installer & Default App Registration** (24 media formats)
- [x] **Auto-Resume & Continue Watching History** (remember exact timestamps per file)
- [x] **Auto-Folder Playlist** (Windows natural sort — `EP2` before `EP10` — auto-queued from sibling files)
- [x] **One-Click Visual Presets & Video Equalizer** (Cinema HDR BT.2390, Anime Crisp, Vivid, Aspect Ratio, Rotate, Color EQ)
- [x] **Native OS Polish (`v0.3.0`)**: Single-Instance window reuse (`<5ms` Named Pipe), Display Sleep Inhibition, Cursor Auto-Hide, Picture-in-Picture (`CompactOverlay`), Right-Click Context Menu, and Windows 11 SMTC Media Keys
- [ ] **Instant Seekbar Thumbnail Previews** (smooth hover previews without slowing playback)
- [ ] **Dual Subtitles & Custom Subtitle Styling** (size, font, position, secondary track)
- [ ] **Direct NAS & Cloud Streaming** (WebDAV / SMB / Emby / Jellyfin direct playback)
- [ ] **Optional Modular AI Subtitle Plugin** (on-demand Whisper/LLM bilingual subtitles without bloating core)

---

## Contributing

Contributions, bug reports, feature requests, and shader/UI PRs are warmly welcome!  
If you like the vision of bringing an **IINA-grade native media player to Windows 11**, please consider giving the repo a ⭐!

## License

Licensed under the [GNU General Public License v3.0](LICENSE).
