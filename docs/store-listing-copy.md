# FluentMPV — Microsoft Store 上架文案与审核填写模板

> 以下内容由本地 `qwen3.5:9b` 模型起草并已完成技术校对，可直接复制粘贴至 **Microsoft Partner Center → Store listings & Properties** 对应字段。

---

## 1. 简体中文（zh-CN）

### 应用简介（Short Description，≤ 100 字）
FluentMPV 是一款专为 Windows 11 打造的现代原生影院视频播放器。采用 WinUI 3 与 In-App Acrylic 材质，100% 免费无广告、零遥测，支持 4K HDR 硬解、动态环境光与全键盘操控。

### 详细描述（Full Description）
FluentMPV 是专为 Windows 11 设计的下一代原生视频播放器，深度融合 WinUI 3 Fluent Design 2 现代美学与 `libmpv` 专业解码能力，提供零广告、零遥测、纯净沉浸的本地与局域网观影体验。

**无边框架构与毛玻璃控制胶囊**：采用无边框原生圆角窗口，完整支持 Windows 11 Snap Layouts 贴靠布局；分离式悬浮 In-App Acrylic 毛玻璃控制胶囊实时透出下方视频流动色彩，鼠标静置 2.8 秒后界面与光标平滑隐退。

**实时画面环境光融合（Dynamic Ambient Glow）**：在 GPU 端低频采样画面四象限边缘色，通过 650ms 平滑色彩插值投射柔和环境光晕（支持柔和 / 影院增强 / 关闭三档及 0%–100% 强度调节），消除暗场与宽银幕黑边的视觉割裂感。

**专业硬解与实时遥测**：基于 D3D11VA 实现硬件加速解码，流畅播放 4K HDR 10-bit（HEVC / AV1 / VP9 / H.264）影片；内置 4 组 HDR 色彩预设与 `2.39:1` 宽银幕遮幅切换，按 `I` 键可呼出实时解码遥测浮窗。

**智能字幕系统**：内置 380ms 字幕智能避让动画，控制栏呼出与隐藏时字幕平滑升降、绝不遮挡重叠；完整支持 ASS/SSA 特效排版，按 `S` 键一键循环切换「中英双语 / 简体中文 / English / 关闭字幕」。

**高效交互与多源播放**：支持 MKV 分段章节进度条与 `240×135` 悬停实时缩略图预览、CompactOverlay 原生画中画、SMTC 系统媒体控制、全部 11 组全流程快捷键，以及 WebDAV / Emby / Jellyfin / SMB 局域网媒体库直连播放。

### 核心特性（Features，建议逐条填入）
- **原生 WinUI 3 设计**：无边框圆角窗口、Snap Layouts 贴靠、Mica 启动背景与 In-App Acrylic 实时毛玻璃控制胶囊。
- **零广告零遥测**：100% 免费开源，无广告、无账号强制登录、无后台数据上报，播放记录仅保存在本地。
- **动态环境光融合**：GPU 4 象限实时采样 + 650ms 色彩平滑插值，支持柔和 / 影院增强 / 关闭（零功耗）。
- **智能字幕避让与双语支持**：控制栏显隐时字幕 380ms 平滑避让，支持 ASS/SSA 全特效与 `S` 键双语快速切换。
- **分段章节条与缩略图预览**：MKV/MP4 章节自动分段，悬停进度条弹性放大滑块并实时预览画面与章节名。
- **4K HDR 硬件加速**：基于 D3D11VA 硬解 HEVC / AV1 / VP9 / H.264，支持 `2.39:1` 宽银幕与实时解码遥测浮窗。
- **局域网媒体库直连**：内置 WebDAV、Emby、Jellyfin 与 SMB 客户端，无需转码直接硬解播放 NAS 影片。
- **原生 Windows 11 集成**：支持 CompactOverlay 画中画、SMTC 锁屏/任务栏媒体控制、防息屏与 11 组快捷键。

### 版本更新说明（Release Notes — v1.5.0）
- 全新 LUMEN 影院级无边框视觉系统与分离式 In-App Acrylic 毛玻璃控制胶囊
- 新增 4 象限 GPU 实时动态环境光融合（支持柔和 / 影院增强 / 关闭与强度滑块）
- 新增 MKV/MP4 分段章节进度条、`240×135` 悬停缩略图预览与 288px 右侧章节队列抽屉
- 新增 380ms 字幕智能避让与 `S` 键四态双语字幕切换
- 新增 `2.39:1` 宽银幕遮幅动画（`C` 键）、纯净观影态（`H` 键）与实时解码遥测卡（`I` 键）

### 搜索关键词（Search Keywords，最多 7 个）
`视频播放器`, `WinUI 3`, `4K HDR`, `MPV`, `无广告播放器`, `双语字幕`, `Windows 11`

---

## 2. English (en-US)

### Short Description
FluentMPV is a modern native Windows 11 cinema video player built with WinUI 3 and In-App Acrylic. 100% free, zero ads, zero telemetry, with 4K HDR hardware decoding and dynamic ambient glow.

### Full Description
FluentMPV is a next-generation native desktop video player built specifically for Windows 11, pairing WinUI 3 Fluent Design 2 aesthetics with the high-performance `libmpv` decoding engine for a completely ad-free, zero-telemetry viewing experience.

**Frameless Design & Floating Acrylic Capsule**: Video reaches right to the native Windows 11 rounded corners with full Snap Layouts support. A detached floating In-App Acrylic control capsule refracts live video colors underneath and fades out smoothly after 2.8 seconds of inactivity.

**Dynamic Ambient Glow**: Low-overhead GPU edge sampling extracts 4-quadrant screen colors and interpolates them smoothly over 650ms (Soft, Vivid, or Off with 0–100% intensity), softening dark scenes and widescreen letterbox bars.

**Hardware-Accelerated 4K HDR**: Powered by D3D11VA hardware decoding for 10-bit HEVC, AV1, VP9, and H.264 playback, complete with 4 HDR color presets, animated `2.39:1` widescreen scope toggle (`C`), and a live Telemetry HUD (`I`).

**Smart Subtitle Lift & Bilingual Support**: Subtitles smoothly glide above the control capsule over 380ms whenever controls appear and settle back down when hidden. Full ASS/SSA fidelity plus instant `S`-key cycling across Dual, Chinese, English, and Off modes.

**Complete Desktop Controls**: Segmented chapter scrubber with `240×135` hover storyboard thumbnails, native `CompactOverlay` Picture-in-Picture, SMTC media controls, 11 full-coverage keyboard shortcuts, and built-in WebDAV / Emby / Jellyfin / SMB LAN streaming.

### Key Features
- **Native WinUI 3 & Fluent Design 2**: Frameless rounded window, Snap Layouts, Mica backdrop, and floating In-App Acrylic capsule.
- **100% Ad-Free & Zero Telemetry**: Completely free with no ads, no trackers, and strictly local preferences and history.
- **Dynamic Ambient Glow**: Real-time 4-quadrant GPU color sampling with 650ms smooth transitions (Soft / Vivid / Off).
- **Smart Subtitle Lift**: 380ms smooth subtitle avoidance with full ASS/SSA rendering and 4-mode bilingual switching (`S`).
- **Segmented Chapter Scrubber**: Automatic chapter segments with elastic thumb micro-interactions and `240×135` hover previews.
- **4K HDR Hardware Decoding**: D3D11VA decoding for HEVC, AV1, VP9, and H.264 plus `2.39:1` scope (`C`) and Telemetry HUD (`I`).
- **Direct LAN Streaming**: Built-in WebDAV, Emby, Jellyfin, and SMB browser for direct playback from your home NAS.
- **Deep Windows 11 Integration**: CompactOverlay PiP, SMTC system media controls, display sleep prevention, and 11 keyboard shortcuts.

### Release Notes (v1.5.0)
- Complete LUMEN frameless WinUI 3 redesign with floating In-App Acrylic control capsule
- Added real-time 4-quadrant GPU Dynamic Ambient Glow (Soft / Vivid / Off + intensity slider)
- Added segmented chapter scrubber, `240×135` hover storyboard thumbnails, and 288px slide-over chapter & queue drawer
- Added 380ms Smart Subtitle Lift and 4-mode bilingual subtitle cycling (`S`)
- Added `2.39:1` widescreen letterbox toggle (`C`), distraction-free mode (`H`), and live Telemetry HUD (`I`)

### Search Keywords
`video player`, `WinUI 3`, `4K HDR`, `mpv`, `no ads`, `subtitles`, `Windows 11`

---

## 3. Partner Center 审核填写模板

### `runFullTrust` 权限声明（Properties → Capabilities）
> `FluentMPV is a native Windows 11 WinUI 3 (Windows App SDK) desktop media player that dynamically links LGPL v2.1+ libmpv-2.dll for local hardware-accelerated video playback via Direct3D 11 / SwapChainPanel. It runs completely non-elevated under standard user privileges and collects zero user data.`

### 给审核员的测试备注（Notes for certification）
> `FluentMPV is an offline and local-network video player that requires no account or sign-in. To test: drag-and-drop any MP4/MKV/WebM video into the window (or click "Import Local Video"). Keyboard shortcuts: Space (Play/Pause), S (cycle subtitle modes), C (toggle 2.39:1 widescreen), I (toggle live hardware-decode Telemetry HUD), H (hide/show UI), F or double-click (Fullscreen), Esc (exit overlays/fullscreen). Open-source LGPL v2.1+ notices are accessible in-app from the Welcome screen and Settings -> About.`

### 隐私政策链接（Privacy Policy URL，必填）
> `https://github.com/dyucode/FluentMPV/blob/main/PRIVACY.md`
> （注：请确保合并发布到 GitHub `main` 后该链接可公开访问。）
