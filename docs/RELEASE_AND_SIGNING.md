# Release, Open-Source Code Signing & `winget` Distribution Guide

FluentMPV's CI workflow (`.github/workflows/release.yml`) is pre-wired for automated builds, unit testing, SHA-256 checksums, `winget` manifest generation, and free open-source code signing via **SignPath Foundation**.

## 1. Free Open-Source Code Signing (Eliminate Windows SmartScreen Warning)

1. Apply for free open-source code signing at **[https://signpath.org/](https://signpath.org/)** (eligible for public OSI-approved GPL-3.0 projects hosted on GitHub).
2. Once approved, create a `FluentMPV` project + `release-signing` policy in SignPath linked to `dyucode/FluentMPV`.
3. Add these two secrets in **GitHub Repo → Settings → Secrets and variables → Actions**:
   - `SIGNPATH_API_TOKEN`
   - `SIGNPATH_ORG_ID`
4. Push any `v*` tag (e.g. `v1.0.0`). GitHub Actions will automatically build, run the xUnit test suite, submit the installer for Authenticode signing, compute `SHA256SUMS.txt`, and attach the signed `.exe` to GitHub Releases.

## 2. Publish to Windows Package Manager (`winget`)

Every release automatically generates ready-to-submit Winget 1.6 manifests under:
`packaging/winget/manifests/d/dyucode/FluentMPV/<version>/` (and attaches them to the GitHub Release).

To publish or update `winget install dyucode.FluentMPV`:

```powershell
# Option A: Using wingetcreate (recommended official Microsoft CLI)
winget install Microsoft.WingetCreate
wingetcreate submit --prtitle "New version: dyucode.FluentMPV version 1.0.0" packaging\winget\manifests\d\dyucode\FluentMPV\1.0.0

# Option B: Manual PR to https://github.com/microsoft/winget-pkgs
# Copy the generated folder into manifests/d/dyucode/FluentMPV/<version>/ and open a PR.
```
