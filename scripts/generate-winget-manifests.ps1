param(
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$InstallerPath,
    [string]$OutputDir = ""
)

$ErrorActionPreference = "Stop"
if (-not (Test-Path $InstallerPath)) {
    throw "Installer not found: $InstallerPath"
}

$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "packaging\winget\manifests\d\dyucode\FluentMPV\$Version"
}
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

$hash = (Get-FileHash -Path $InstallerPath -Algorithm SHA256).Hash.ToUpperInvariant()
$fileName = Split-Path -Leaf $InstallerPath
$releaseUrl = "https://github.com/dyucode/FluentMPV/releases/download/v$Version/$fileName"
$releaseDate = (Get-Date).ToUniversalTime().ToString("yyyy-MM-dd")

# Also write SHA256SUMS.txt alongside installer
$distDir = Split-Path -Parent $InstallerPath
Set-Content -Path (Join-Path $distDir "SHA256SUMS.txt") -Value "$hash  $fileName" -Encoding UTF8

# 1. Version manifest
@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.1.6.0.schema.json
PackageIdentifier: dyucode.FluentMPV
PackageVersion: $Version
DefaultLocale: en-US
ManifestType: version
ManifestVersion: 1.6.0
"@ | Set-Content -Path (Join-Path $OutputDir "dyucode.FluentMPV.yaml") -Encoding UTF8

# 2. Installer manifest
@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.1.6.0.schema.json
PackageIdentifier: dyucode.FluentMPV
PackageVersion: $Version
Platform:
  - Windows.Desktop
MinimumOSVersion: 10.0.19041.0
InstallerType: inno
Scope: user
UpgradeBehavior: install
ReleaseDate: $releaseDate
FileExtensions:
  - mp4
  - mkv
  - mov
  - webm
  - avi
  - ts
  - flv
  - mp3
  - flac
Installers:
  - Architecture: x64
    InstallerUrl: $releaseUrl
    InstallerSha256: $hash
    InstallerSwitches:
      Silent: /CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
      SilentWithProgress: /CURRENTUSER /SILENT /SUPPRESSMSGBOXES /NORESTART
ManifestType: installer
ManifestVersion: 1.6.0
"@ | Set-Content -Path (Join-Path $OutputDir "dyucode.FluentMPV.installer.yaml") -Encoding UTF8

# 3. DefaultLocale manifest
@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.1.6.0.schema.json
PackageIdentifier: dyucode.FluentMPV
PackageVersion: $Version
PackageLocale: en-US
Publisher: dyucode
PublisherUrl: https://github.com/dyucode
PublisherSupportUrl: https://github.com/dyucode/FluentMPV/issues
PackageName: FluentMPV
PackageUrl: https://github.com/dyucode/FluentMPV
License: GPL-3.0
LicenseUrl: https://github.com/dyucode/FluentMPV/blob/main/LICENSE
ShortDescription: Modern, 100% ad-free native Windows 11 video player built with WinUI 3 and libmpv.
Description: >-
  FluentMPV is an IINA-inspired native Windows 11 media player powered by libmpv and a persistent
  Direct3D 11 GPU bridge. Features hover seekbar thumbnails, built-in GLSL shaders, dual subtitles,
  direct NAS/WebDAV/Emby/Jellyfin streaming, Picture-in-Picture, and Stats for Nerds — 100% ad-free
  with zero telemetry.
Tags:
  - video-player
  - media-player
  - mpv
  - libmpv
  - winui3
  - hdr
  - open-source
ReleaseNotesUrl: https://github.com/dyucode/FluentMPV/releases/tag/v$Version
ManifestType: defaultLocale
ManifestVersion: 1.6.0
"@ | Set-Content -Path (Join-Path $OutputDir "dyucode.FluentMPV.locale.en-US.yaml") -Encoding UTF8

Write-Host "Generated winget manifests in $OutputDir (SHA256=$hash)" -ForegroundColor Green
