param(
    [string]$TargetDir = (Join-Path $PSScriptRoot "..\native\win-x64")
)

$ErrorActionPreference = "Stop"

Write-Host "Fetching latest libmpv (win-x64) release from shinchiro/mpv-winbuild-cmake..." -ForegroundColor Cyan
$releases = Invoke-RestMethod -Uri "https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/latest" -Headers @{"User-Agent"="WinUIMpvPlayer-Setup"}
$asset = $releases.assets | Where-Object { $_.name -like "mpv-dev-x86_64-2*.7z" } | Select-Object -First 1

if (-not $asset) {
    throw "Could not find mpv-dev-x86_64 asset in latest release."
}

New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null
$tmpDir = Join-Path $env:TEMP ("mpv-dev-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null

try {
    $archivePath = Join-Path $tmpDir $asset.name
    Write-Host "Downloading $($asset.name)..." -ForegroundColor Cyan
    curl.exe -L -sS -o $archivePath $asset.browser_download_url

    Write-Host "Extracting libmpv-2.dll..." -ForegroundColor Cyan
    tar.exe -xf $archivePath -C $tmpDir

    $dll = Get-ChildItem -Path $tmpDir -Recurse -Filter "libmpv-2.dll" | Select-Object -First 1
    if (-not $dll) {
        throw "libmpv-2.dll not found inside archive."
    }

    $destPath = Join-Path $TargetDir "libmpv-2.dll"
    Copy-Item -Path $dll.FullName -Destination $destPath -Force
    Write-Host "Done! Saved to $destPath ($([math]::Round((Get-Item $destPath).Length / 1MB, 1)) MB)" -ForegroundColor Green
}
finally {
    Remove-Item -Recurse -Force $tmpDir -ErrorAction SilentlyContinue
}
