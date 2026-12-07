<#
.SYNOPSIS
    Builds Microsoft Store-compliant MSIX packages for FluentMPV (x64 & ARM64)
    and optionally runs Windows App Certification Kit (WACK) validation.
#>
param(
    [string[]]$Platforms = @("x64", "ARM64"),
    [string]$Configuration = "Release",
    [string]$Publisher = "CN=Dyucode",
    [switch]$RunWack
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$projPath = Join-Path $repoRoot "src\WinUIMpvPlayer\WinUIMpvPlayer.csproj"
$outRoot  = Join-Path $repoRoot "artifacts\msix-store"

if (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe") {
    $env:DOTNET_ROOT = "$env:USERPROFILE\.dotnet"
    $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
}

New-Item -ItemType Directory -Force -Path $outRoot | Out-Null

foreach ($arch in $Platforms) {
    $rid = if ($arch -ieq "ARM64") { "win-arm64" } else { "win-x64" }
    $nativeDll = Join-Path $repoRoot "native\$rid\libmpv-2.dll"

    if (-not (Test-Path $nativeDll)) {
        Write-Warning "[$arch] $nativeDll not found. Ensure an LGPL v2.1+ libmpv-2.dll ($arch) is placed in native\$rid\ before Partner Center submission."
    } else {
        Write-Host "[$arch] Found bundled libmpv-2.dll at $nativeDll" -ForegroundColor Green
    }

    $archOut = Join-Path $outRoot "$arch\"
    New-Item -ItemType Directory -Force -Path $archOut | Out-Null

    Write-Host "[$arch] Building MSIX Store package ($rid)..." -ForegroundColor Cyan
    dotnet build $projPath `
        -c $Configuration `
        -p:StoreBuild=true `
        -p:Platform=$arch `
        -p:RuntimeIdentifier=$rid `
        -p:AppxPackageDir="$archOut"

    if ($LASTEXITCODE -ne 0) {
        throw "MSIX build failed for architecture $arch (exit code $LASTEXITCODE)."
    }
}

Write-Host "`nMSIX Store artifacts generated under: $outRoot" -ForegroundColor Green
Get-ChildItem -Path $outRoot -Recurse -Include *.msix, *.msixupload | ForEach-Object {
    Write-Host "  -> $($_.FullName) ($([Math]::Round($_.Length / 1MB, 2)) MB)"
}

if ($RunWack) {
    $appCert = "${env:ProgramFiles(x86)}\Windows Kits\10\App Certification Kit\appcert.exe"
    if (Test-Path $appCert) {
        $x64Msix = Get-ChildItem -Path (Join-Path $outRoot "x64") -Recurse -Filter *.msix | Select-Object -First 1
        if ($x64Msix) {
            $wackReport = Join-Path $outRoot "wack-report-x64.xml"
            Write-Host "Running Windows App Certification Kit (WACK) on $($x64Msix.Name)..." -ForegroundColor Cyan
            & $appCert test -apptype desktop -packagefullname $x64Msix.FullName -reportoutputpath $wackReport
        }
    } else {
        Write-Warning "Windows App Certification Kit (appcert.exe) not found in Windows Kits\10."
    }
}
