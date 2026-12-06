param(
    [string]$Version = "0.3.1"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$publishDir = Join-Path $repoRoot "publish\win-x64"
$distDir = Join-Path $repoRoot "dist"
$csproj = Join-Path $repoRoot "src\WinUIMpvPlayer\WinUIMpvPlayer.csproj"
$iss = Join-Path $repoRoot "installer\FluentMPV.iss"

# Ensure libmpv-2.dll exists
$libmpv = Join-Path $repoRoot "native\win-x64\libmpv-2.dll"
if (-not (Test-Path $libmpv)) {
    Write-Host "libmpv-2.dll not found. Running fetch-libmpv.ps1..." -ForegroundColor Yellow
    & (Join-Path $PSScriptRoot "fetch-libmpv.ps1")
}

# Locate dotnet SDK
$dotnet = "dotnet"
if (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe") {
    $env:DOTNET_ROOT = "$env:USERPROFILE\.dotnet"
    $env:PATH = "$env:USERPROFILE\.dotnet;$env:PATH"
    $dotnet = "$env:USERPROFILE\.dotnet\dotnet.exe"
}

# Clean & Publish self-contained win-x64 build
if (Test-Path $publishDir) {
    Remove-Item -Recurse -Force $publishDir
}
New-Item -ItemType Directory -Force -Path $publishDir, $distDir | Out-Null

Write-Host "Publishing self-contained FluentMPV v$Version (win-x64)..." -ForegroundColor Cyan
& $dotnet publish $csproj -c Release -r win-x64 --self-contained true -p:WindowsAppSDKSelfContained=true -p:DebugType=None -p:DebugSymbols=false -o $publishDir --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

# Remove PDBs, unused phone resources, unused WebView2, and unused locale folders to keep installer ultra-slim
Get-ChildItem -Path $publishDir -Recurse -Include "*.pdb","*Phone.dll*","*WebView2*" | Remove-Item -Force -ErrorAction SilentlyContinue
$keepLocales = @("en-US", "zh-CN", "zh-TW", "ja-JP", "runtimes")
Get-ChildItem -Path $publishDir -Directory | Where-Object { $keepLocales -notcontains $_.Name -and $_.Name -match "^[a-z]{2,3}(-[A-Za-z0-9]+)+$" } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue

# Locate Inno Setup Compiler (ISCC.exe)
$isccCandidates = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 7\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 7\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    Write-Host "Inno Setup not found. Installing Inno Setup 7 (user-level)..." -ForegroundColor Yellow
    $setup = Join-Path $env:TEMP "innosetup-7.1.1-x64.exe"
    $dir = "$env:LOCALAPPDATA\Programs\Inno Setup 7"
    curl.exe -L -sS -o $setup "https://github.com/jrsoftware/issrc/releases/download/is-7_1_1/innosetup-7.1.1-x64.exe"
    Start-Process -FilePath $setup -ArgumentList "/CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=`"$dir`"" -Wait
    Remove-Item $setup -Force -ErrorAction SilentlyContinue
    $iscc = Join-Path $dir "ISCC.exe"
}
if (-not (Test-Path $iscc)) {
    throw "Inno Setup (ISCC.exe) installation failed."
}

Write-Host "Building Windows installer via $iscc..." -ForegroundColor Cyan
& $iscc "/DMyAppVersion=$Version" $iss
if ($LASTEXITCODE -ne 0) { throw "ISCC compilation failed." }

$outExe = Join-Path $distDir "FluentMPV-Setup-$Version-x64.exe"
$sizeMB = [math]::Round((Get-Item $outExe).Length / 1MB, 2)
Write-Host "SUCCESS! Installer created: $outExe ($sizeMB MB)" -ForegroundColor Green
