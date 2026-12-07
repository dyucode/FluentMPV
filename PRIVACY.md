# FluentMPV Privacy Policy / 隐私政策

**Effective Date / 生效日期:** December 2026  
**Application / 适用软件:** FluentMPV (Windows 11 Desktop & Microsoft Store Edition)

---

## 1. Zero Telemetry & Zero Data Collection / 零遥测与零数据收集

FluentMPV is built on a strict **100% Ad-Free, Zero-Telemetry** architecture:

- **No Personal Data Collected:** FluentMPV does **not** collect, transmit, store on external servers, or share any personal information, device identifiers, viewing history, file names, IP addresses, or usage analytics.
- **No Crash Uploads:** Any diagnostic logs or crash reports remain strictly on your local disk (`%LOCALAPPDATA%\FluentMPV\diagnostics`) and are never uploaded anywhere unless you manually export and share them.
- **No Ads or Trackers:** FluentMPV embeds zero advertising SDKs and zero third-party tracking libraries.

FluentMPV 严格遵循 **100% 无广告、零遥测** 原则：
- **不收集任何个人数据**：应用不会向任何外部服务器收集、上传或共享您的个人信息、设备标识符、观影记录、文件名或使用习惯分析。
- **不自动上传崩溃日志**：所有本地诊断记录仅保存在本机 `%LOCALAPPDATA%\FluentMPV\diagnostics` 目录中。
- **无任何广告或追踪器**：不包含任何广告 SDK 或第三方追踪代码。

---

## 2. Local Storage & Sandbox Permissions / 本地存储与系统权限用途

- **Local Preferences & Continue Watching (`FutureAccessList` / `MostRecentlyUsedList`):** User preferences and playback resume timestamps are stored locally on your device. When you open files via `FileOpenPicker`, drag-and-drop, or Explorer file associations, Windows grants scoped access tokens so FluentMPV can resume playback seamlessly.
- **`videosLibrary` / `musicLibrary`:** Used solely on your local machine to discover matching external subtitle files (`.srt`, `.ass`, `.vtt`) and adjacent episode files in the same folder for continuous playback.
- **`internetClient` & `privateNetworkClientServer`:** Used **only** when you explicitly open a network stream URL (HTTP/HTTPS/HLS) or connect to your own NAS / WebDAV / Emby / Jellyfin / SMB media server. Credentials you enter for your private NAS stay strictly on your local device.

---

## 3. Contact / 联系方式

For privacy questions or open-source inquiries, please visit the official repository:  
https://github.com/dyucode/FluentMPV
