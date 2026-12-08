param(
    [switch]$Lgpl,
    [ValidateSet("x64", "arm64")]
    [string]$Arch = "x64",
    [string]$TargetDir = ""
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($TargetDir)) {
    $folderName = if ($Lgpl) { "win-$Arch-lgpl" } else { "win-$Arch" }
    $TargetDir = Join-Path $PSScriptRoot "..\native\$folderName"
}

$archPattern = if ($Arch -eq "arm64") { "aarch64" } else { "x86_64" }
$repo = if ($Lgpl) { "zhongfly/mpv-winbuild" } else { "shinchiro/mpv-winbuild-cmake" }
$assetGlob = if ($Lgpl) { "mpv-dev-lgpl-$archPattern-2*.7z" } else { "mpv-dev-$archPattern-2*.7z" }

Write-Host "Fetching latest libmpv ($Arch, LGPL=$Lgpl) from $repo..." -ForegroundColor Cyan
$releases = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/releases/latest" -Headers @{ "User-Agent" = "FluentMPV-Setup" }
$asset = $releases.assets | Where-Object { $_.name -like $assetGlob } | Select-Object -First 1

if (-not $asset) {
    throw "Could not find asset matching '$assetGlob' in $repo latest release."
}

New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null
$tmpDir = Join-Path $env:TEMP ("mpv-dev-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null

try {
    $archivePath = Join-Path $tmpDir $asset.name
    Write-Host "Downloading $($asset.name) ($([math]::Round($asset.size / 1MB, 1)) MB)..." -ForegroundColor Cyan
    curl.exe -L -sS -o $archivePath $asset.browser_download_url

    Write-Host "Extracting libmpv-2.dll..." -ForegroundColor Cyan
    tar.exe -xf $archivePath -C $tmpDir

    $dll = Get-ChildItem -Path $tmpDir -Recurse -Filter "libmpv-2.dll" | Select-Object -First 1
    if (-not $dll) {
        throw "libmpv-2.dll not found inside archive."
    }

    $destPath = Join-Path $TargetDir "libmpv-2.dll"
    Copy-Item -Path $dll.FullName -Destination $destPath -Force
    Write-Host "Saved to $destPath ($([math]::Round((Get-Item $destPath).Length / 1MB, 1)) MB)" -ForegroundColor Green

    if ($Lgpl -and $Arch -eq "x64") {
        Write-Host "Verifying LGPL v2.1+ build flags on $destPath..." -ForegroundColor Cyan
        $escapedPath = $destPath.Replace('\', '\\')
        $typeName = "MpvLgplVerifier_" + ([Guid]::NewGuid().ToString("N").Substring(0, 8))
        Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class $typeName {
    [DllImport("$escapedPath", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_create();
    [DllImport("$escapedPath", CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_initialize(IntPtr ctx);
    [DllImport("$escapedPath", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr mpv_get_property_string(IntPtr ctx, [MarshalAs(UnmanagedType.LPStr)] string name);
    [DllImport("$escapedPath", CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_terminate_destroy(IntPtr ctx);
    public static string GetProp(IntPtr ctx, string name) {
        IntPtr p = mpv_get_property_string(ctx, name);
        return p == IntPtr.Zero ? string.Empty : Marshal.PtrToStringAnsi(p);
    }
}
"@
        $t = [Type]$typeName
        $h = $t::mpv_create()
        try {
            $t::mpv_initialize($h) | Out-Null
            $ver = $t::GetProp($h, "mpv-version")
            $cfg = $t::GetProp($h, "mpv-configuration")
            Write-Host "  mpv-version      : $ver" -ForegroundColor Gray
            Write-Host "  mpv-configuration: $cfg" -ForegroundColor Gray
            if ($cfg -notmatch "-Dgpl=false") {
                throw "LGPL verification FAILED: mpv-configuration does not contain '-Dgpl=false'!"
            }
            if ($cfg -match "-Ddvdnav=enabled" -or $cfg -match "-Drubberband=enabled") {
                throw "LGPL verification FAILED: GPL modules (dvdnav/rubberband) are enabled!"
            }
            Write-Host "LGPL v2.1+ compliance VERIFIED (-Dgpl=false, zero GPL modules)." -ForegroundColor Green
        }
        finally {
            if ($h -ne [IntPtr]::Zero) {
                $t::mpv_terminate_destroy($h)
            }
        }
    }
}
finally {
    Remove-Item -Recurse -Force $tmpDir -ErrorAction SilentlyContinue
}
