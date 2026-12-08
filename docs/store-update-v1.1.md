# Microsoft Store Update Kit — FluentMPV v1.1.0 (Store Package `1.5.1.0`)

> **Version Note for Partner Center**: Because Submission 1 was uploaded as `1.5.0.0`, Microsoft Partner Center requires every subsequent `.msixupload` package to have a strictly higher package version. This update package is built as **`FluentMPV_1.5.1.0_x64.msixupload`** (verified LGPL v2.1+ `libmpv-2.dll`, `-Dgpl=false`), corresponding to **FluentMPV v1.1.0** on GitHub.

---

## Package & Screenshot Files to Upload

- **MSIX Upload Package**: `artifacts\msix-store\FluentMPV_1.5.1.0_x64.msixupload` (56.48 MB, verified LGPL v2.1+)
- **Desktop Screenshots (1920×1080, English UI)**:
  1. `assets\welcome.png` — *Library Hero Welcome Screen with Full-Bleed Backdrop & Frosted-Glass Shelf*
  2. `assets\playback.png` — *4K HDR Playback with Floating Translucent Stats for Nerds & Acrylic OSC*
  3. `assets\network.png` — *Modern Network Media Library (SMB / WebDAV / Emby / Jellyfin Direct Play)*

---

## English — "What's new in this version" (Copy & Paste into Partner Center)

```text
FluentMPV v1.1.0 — Library Hero, Floating Stats & Network Media Library Redesign

• Full-Bleed Cinema Hero Welcome Screen: Resume watching over a full-window movie backdrop with an ultra-translucent frosted-glass shelf for Recent Playback and Media Sources, plus a smooth 260ms Cinema Dimming transition into playback.
• Floating Translucent Stats for Nerds (I): Redesigned frosted-glass telemetry overlay with bold headers, live bitrate / read-activity / buffer health graphs, drag-to-reposition, and instant dismissal via ×, I, or Esc.
• Redesigned Network Media Library (Ctrl+L): Clean two-pane browser with a dedicated Add/Edit Source Wizard, Win32 SMB auto-share discovery (just enter a hostname/IP or pick a shared folder via the native Windows Folder Picker), Emby & Jellyfin username/password login with real poster grid view, clickable breadcrumbs, instant search, sorting, Pin to Home, and automatic sibling episode queueing.
• Windows 11 Native Polish: Refined Segoe UI Variable typography, customizable accent color presets + Hex picker, dedicated About page inside Settings, and 1-click return from Picture-in-Picture mode.
• Security & Reliability: All saved NAS / WebDAV / Emby credentials are now encrypted at rest using Windows DPAPI (CurrentUser scope), with Roslyn static code analysis enforced at 0 warnings.
```

---

## English — Updated Short Description (Optional)

```text
Native Windows 11 cinema video player powered by libmpv. Full-bleed Library Hero UI, floating Acrylic controls, 4K HDR tone-mapping, dual subtitles, and direct SMB / WebDAV / Emby / Jellyfin streaming. 100% ad-free with zero telemetry.
```

---

## Notes for Certification (Copy & Paste into Partner Center)

```text
FluentMPV v1.1.0 (MSIX package 1.5.1.0) is an update to dyuuuu.FluentMPV.
- Bundles verified LGPL v2.1+ libmpv-2.dll (-Dgpl=false) for Store compliance.
- 100% offline/local media player with optional user-initiated LAN/NAS streaming (SMB, WebDAV, Emby, Jellyfin).
- All user-entered network server credentials are encrypted at rest using Windows DPAPI (CryptProtectData, CurrentUser scope).
- No ads, no telemetry, no account required.
```
