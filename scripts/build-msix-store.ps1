<#
.SYNOPSIS
    Builds Microsoft Store-compliant LGPL MSIX & .msixupload packages for FluentMPV,
    verifies libmpv-2.dll LGPL v2.1+ compliance (-Dgpl=false), optionally injects
    Partner Center Product Identity into Package.appxmanifest, and runs WACK if requested.
#>
param(
    [string[]]$Platforms = @("x64"),
    [string]$Configuration = "Release",
    [string]$IdentityName = "",
    [string]$Publisher = "",
    [string]$PublisherDisplayName = "",
    [string]$Version = "",
    [switch]$RunWack
)

$ErrorActionPreference = "Stop"
$repoRoot     = Split-Path -Parent $PSScriptRoot
$projPath     = Join-Path $repoRoot "src\WinUIMpvPlayer\WinUIMpvPlayer.csproj"
$manifestPath = Join-Path $repoRoot "src\WinUIMpvPlayer\Package.appxmanifest"
$outRoot      = Join-Path $repoRoot "artifacts\msix-store"

if (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe") {
    $env:DOTNET_ROOT = "$env:USERPROFILE\.dotnet"
    $env:PATH = "$env:DOTNET_ROOT;$env:PATH"
}

# Step 1: Inject Partner Center Product Identity if supplied
if ($IdentityName -or $Publisher -or $PublisherDisplayName -or $Version) {
    Write-Host "Updating Package.appxmanifest with Partner Center Identity..." -ForegroundColor Cyan
    [xml]$xml = Get-Content -Path $manifestPath -Raw -Encoding UTF8
    if ($IdentityName)         { $xml.Package.Identity.Name = $IdentityName }
    if ($Publisher)            { $xml.Package.Identity.Publisher = $Publisher }
    if ($Version)              { $xml.Package.Identity.Version = $Version }
    if ($PublisherDisplayName) { $xml.Package.Properties.PublisherDisplayName = $PublisherDisplayName }

    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    $sw = New-Object System.IO.StreamWriter($manifestPath, $false, $utf8NoBom)
    $xml.Save($sw)
    $sw.Close()
}

[xml]$manifestCheck = Get-Content -Path $manifestPath -Raw -Encoding UTF8
$curIdentity  = $manifestCheck.Package.Identity.Name
$curPublisher = $manifestCheck.Package.Identity.Publisher
$curVersion   = $manifestCheck.Package.Identity.Version
Write-Host "Manifest Identity: Name='$curIdentity' | Publisher='$curPublisher' | Version='$curVersion'" -ForegroundColor Gray
if ($curPublisher -eq "CN=Dyucode") {
    Write-Warning "Package.appxmanifest still uses placeholder Publisher='CN=Dyucode'. Pass -IdentityName, -Publisher, -PublisherDisplayName from Partner Center before final upload!"
}

New-Item -ItemType Directory -Force -Path $outRoot | Out-Null

foreach ($arch in $Platforms) {
    $archLower = $arch.ToLowerInvariant()
    $rid = if ($archLower -eq "arm64") { "win-arm64" } else { "win-x64" }
    $lgplDll = Join-Path $repoRoot "native\$rid-lgpl\libmpv-2.dll"

    if (-not (Test-Path $lgplDll)) {
        Write-Host "[$arch] LGPL libmpv-2.dll not found at $lgplDll. Fetching automatically..." -ForegroundColor Yellow
        & (Join-Path $PSScriptRoot "fetch-libmpv.ps1") -Lgpl -Arch $archLower
    }
    if (-not (Test-Path $lgplDll)) {
        throw "[$arch] Required LGPL libmpv-2.dll missing at $lgplDll."
    }

    # Step 2: Mandatory LGPL v2.1+ verification for x64 before Store packaging
    if ($archLower -eq "x64") {
        $escapedPath = $lgplDll.Replace('\', '\\')
        $typeName = "StoreLgplCheck_" + ([Guid]::NewGuid().ToString("N").Substring(0, 8))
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
            $cfg = $t::GetProp($h, "mpv-configuration")
            if ($cfg -notmatch "-Dgpl=false") {
                throw "BLOCKED: $lgplDll is NOT an LGPL build (-Dgpl=false missing)!"
            }
            Write-Host "[$arch] LGPL v2.1+ check PASSED (-Dgpl=false verified)." -ForegroundColor Green
        }
        finally {
            if ($h -ne [IntPtr]::Zero) { $t::mpv_terminate_destroy($h) }
        }
    }

    $archOut = Join-Path $outRoot "$arch\"
    if (Test-Path $archOut) {
        Remove-Item -Recurse -Force $archOut
    }
    New-Item -ItemType Directory -Force -Path $archOut | Out-Null

    Write-Host "[$arch] Building LGPL MSIX Store package ($rid)..." -ForegroundColor Cyan
    dotnet build $projPath `
        -c $Configuration `
        -p:StoreBuild=true `
        -p:Platform=$arch `
        -p:RuntimeIdentifier=$rid `
        -p:AppxPackageDir="$archOut"

    if ($LASTEXITCODE -ne 0) {
        throw "MSIX build failed for architecture $arch (exit code $LASTEXITCODE)."
    }

    # Step 3: Create Partner Center .msixupload bundle wrapping the .msix
    $msixFile = Get-ChildItem -Path $archOut -Recurse -Filter "*.msix" | Where-Object { $_.FullName -notmatch "\\Dependencies\\" } | Select-Object -First 1
    if ($msixFile) {
        $uploadPath = Join-Path $outRoot "FluentMPV_${curVersion}_${archLower}.msixupload"
        if (Test-Path $uploadPath) { Remove-Item $uploadPath -Force }
        Add-Type -AssemblyName System.IO.Compression
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [System.IO.Compression.ZipFile]::Open($uploadPath, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $msixFile.FullName, $msixFile.Name, [System.IO.Compression.CompressionLevel]::NoCompression) | Out-Null
        }
        finally {
            $zip.Dispose()
        }
        Write-Host "[$arch] Store upload bundle created: $uploadPath ($([math]::Round((Get-Item $uploadPath).Length / 1MB, 2)) MB)" -ForegroundColor Green
    }
}

Write-Host "`nStore artifacts ready under: $outRoot" -ForegroundColor Green
Get-ChildItem -Path $outRoot -File -Include *.msixupload | ForEach-Object {
    Write-Host "  [UPLOAD] $($_.FullName) ($([Math]::Round($_.Length / 1MB, 2)) MB)"
}

if ($RunWack) {
    $appCert = "${env:ProgramFiles(x86)}\Windows Kits\10\App Certification Kit\appcert.exe"
    if (Test-Path $appCert) {
        $x64Msix = Get-ChildItem -Path (Join-Path $outRoot "x64") -Recurse -Filter "*.msix" | Where-Object { $_.FullName -notmatch "\\Dependencies\\" } | Select-Object -First 1
        if ($x64Msix) {
            $wackReport = Join-Path $outRoot "wack-report-x64.xml"
            Write-Host "Running Windows App Certification Kit (WACK) on $($x64Msix.Name)..." -ForegroundColor Cyan
            & $appCert test -apptype desktop -packagefullname $x64Msix.FullName -reportoutputpath $wackReport
        }
    } else {
        Write-Warning "Windows App Certification Kit (appcert.exe) not found in Windows Kits\10."
    }
}
