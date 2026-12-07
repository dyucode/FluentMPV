# Third-Party Open-Source Notices & LGPL v2.1+ Compliance

FluentMPV is licensed under the MIT License and dynamically links unmodified open-source multimedia libraries.

## 1. libmpv & FFmpeg (LGPL v2.1+)

For Microsoft Store (MSIX) distribution, `libmpv-2.dll` (and its underlying `FFmpeg` & `libass` components) **must be built under the GNU Lesser General Public License v2.1 or later (LGPL v2.1+)** without `--enable-gpl` modules.

- **Dynamic Linking Guarantee:** FluentMPV loads `libmpv-2.dll` dynamically via P/Invoke at runtime. Users are free to inspect, modify, or replace `libmpv-2.dll` with a compatible ABI build in unpackaged deployments, or rebuild FluentMPV from source against a modified LGPL `libmpv`.
- **mpv Source Code:** https://github.com/mpv-player/mpv
- **FFmpeg Source Code:** https://ffmpeg.org/download.html
- **LGPL v2.1 License Text:** https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html

## 2. Additional Open-Source Libraries

- **libass** (ISC License) — ASS/SSA subtitle rendering engine: https://github.com/libass/libass
- **dav1d** (BSD 2-Clause License) — AV1 decoder: https://code.videolan.org/videolan/dav1d
- **Microsoft Windows App SDK / WinUI 3** (MIT License): https://github.com/microsoft/WindowsAppSDK
- **Silk.NET** (MIT License) — Direct3D 11 / DXGI / OpenGL bindings: https://github.com/dotnet/Silk.NET
- **OpenTK** (MIT License) — WGL / OpenGL context interop: https://github.com/opentk/opentk
