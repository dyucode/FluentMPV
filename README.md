# WinUI MPV Player *(Prototype)*

> A modern, native Windows 11 video player built with **WinUI 3** and **libmpv**, inspired by macOS's [IINA](https://github.com/iina/iina).

## Architecture Highlights

- **Zero-Copy GPU Rendering (`WGL_NV_DX_interop2`)**: Bridges `libmpv`'s OpenGL render context directly into a WinUI 3 Direct3D 11 `SwapChainPanel` — completely eliminating Win32 airspace clipping so native Windows 11 Acrylic/Mica glass controls float seamlessly above 4K hardware-decoded video.
- **Native Windows 11 Fluent Design**: Borderless dark chrome, floating glass On-Screen Controller (OSC) with smooth auto-fade, glass side drawer for Audio/Subtitles & Playlist, and minimalist OSD feedback pills.
- **Powered by `libmpv`**: Out-of-the-box hardware decoding (`hwdec=auto-safe`), HDR tone-mapping, fuzzy subtitle auto-loading, pitch-corrected playback speed, and network streaming (`yt-dlp`).

## Project Layout

```text
├── scripts/
│   └── fetch-libmpv.ps1          # Downloads latest win-x64 libmpv-2.dll
├── native/win-x64/               # Place libmpv-2.dll here (gitignored)
└── src/WinUIMpvPlayer/
    ├── Core/                     # UTF-8 safe libmpv P/Invoke & event-driven engine
    ├── Rendering/                # D3D11 + OpenGL SwapChainPanel zero-copy host
    └── UI/                       # WinUI 3 IINA-inspired MainWindow & glass controls
```

## Quick Start (Windows 11 x64)

1. Install [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
2. Download `libmpv-2.dll`:
   ```powershell
   .\scripts\fetch-libmpv.ps1
   ```
3. Build & run:
   ```powershell
   dotnet run --project src\WinUIMpvPlayer\WinUIMpvPlayer.csproj -c Release -r win-x64
   ```

## Keyboard Shortcuts

| Key | Action |
| :--- | :--- |
| `Space` | Play / Pause |
| `Left` / `Right` | Seek -5s / +5s (hold `Shift` for ±30s) |
| `Up` / `Down` / Mouse Wheel | Volume ±5% (up to 150%) |
| `M` | Mute / Unmute |
| `F` / `Enter` / Double-Click | Toggle Fullscreen |
| `Esc` | Close Drawer / Exit Fullscreen |
| `,` / `.` | Previous / Next Frame |
| `[` / `]` / `Backspace` | Decrease / Increase / Reset Speed |
| `S` | Save Screenshot (`Pictures\WinUIMpvPlayer`) |
| `Ctrl+O` / `Ctrl+U` | Open Local File / Open Stream URL |

## License

GPL-3.0
