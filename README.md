<div align="center">
  <h1><img src="docs/assets/precue-logo.svg" alt="Precue" width="420"></h1>
  <p>Local checks for FL Studio projects, presets, and bitmaps.</p>
  <p>
    <img src="https://img.shields.io/badge/version-0.1.0-477a69?style=flat-square" alt="Version 0.1.0">
    <img src="https://img.shields.io/badge/Windows-x64-405977?style=flat-square" alt="Windows x64">
    <img src="https://img.shields.io/badge/release-early-e2ac45?style=flat-square" alt="Early release">
    <a href="https://github.com/Snowfall-Research/Precue/actions/workflows/windows.yml"><img src="https://github.com/Snowfall-Research/Precue/actions/workflows/windows.yml/badge.svg" alt="Windows CI"></a>
  </p>
  <p>
    <a href="#get-started">Get started</a> ·
    <a href="#overview">Overview</a> ·
    <a href="#scan-results">Results</a> ·
    <a href="#coverage-and-limits">Coverage</a> ·
    <a href="#build-from-source">Build</a> ·
    <a href="#troubleshooting">Troubleshooting</a>
  </p>
</div>

> [!IMPORTANT]
> **Precue 0.1.0 is an early release.** A no-match result applies only to the
> data and checks that completed. Image-Line fixed the disclosed issue in FL
> Studio 2026.2. [Image-Line security advisory](https://forum.image-line.com/viewtopic.php?t=343883)

## Get started

1. Download `Precue-Setup-0.1.0-win-x64.exe` and double-click it.
2. Click **Install**.
3. Right-click a supported file and select **Scan with Precue**. If Explorer
   shows the compact menu, select **Show more options** first.

The `precue-win-x64` artifact from a successful Windows CI run contains the
installer and its SHA-256 checksum. Extract the artifact before running Setup.
[Windows CI runs](https://github.com/Snowfall-Research/Precue/actions/workflows/windows.yml)

Precue installs for the current Windows user. To remove it, open **Settings >
Apps > Installed apps > Precue > Uninstall**. The 0.1.0 installer is unsigned.

## Overview

I put Precue together for friends who share FL Studio projects and presets and
can't move to a patched build right away. I wanted them to have a check they
could run before opening a file someone sent them. I'll keep improving the
coverage and tests as the project grows.

Precue checks selected files locally, on demand, with read-only access. It
streams supported archive entries in memory and shows the result in Explorer.

## Scan results

| Result | Meaning | Exit code |
| --- | --- | ---: |
| **Known bitmap overflow indicator** | A bitmap header matches the disclosed indicator. Verify the source before opening the file. | 1 |
| **Bitmap header inconsistency** | A bitmap failed a structural check. Ordinary corruption can cause this. | 1 |
| **Scan incomplete** | Some relevant data could not be checked. | 2 |
| **No matching indicator found** | The examined content passed this release's checks. | 0 |
| **No supported files in this ZIP** | The archive contained no supported direct entries to scan. | 3 |

A finding can appear alongside incomplete coverage. The output reports both and
returns exit code 1.

## Coverage and limits

| Input or limit | Coverage |
| --- | --- |
| `.flp`, `.fst` | FL container record boundaries, embedded BMPs, and recognized packed DIBs at the start of a plugin-state record. |
| `.bmp`, `.dib` | Supported standalone bitmap headers. For supported uncompressed bitmaps, palette and padded pixel rows are checked against available data. |
| ZIP and ZIP64 | Direct supported entries, including files in folders. |
| Size | Standalone scans support up to 4 GiB. ZIP scans have separate 4 GiB compressed and uncompressed entry-data budgets. |
| ZIP directory | Up to 4 MiB and 4,096 entries. |

Nested ZIPs, encrypted entries, unsupported record layouts, ZIP checksum
mismatches, and exceeded limits can make a scan incomplete.

## Build from source

Build on Windows x64 with the .NET 10 SDK, Visual Studio's **Desktop development
with C++** workload, and a Windows SDK. Run the following from the source
directory. [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) · [Native AOT prerequisites](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/#prerequisites)

```powershell
dotnet publish -c Release -r win-x64 -o .\dist\win-x64 --source https://api.nuget.org/v3/index.json
powershell -NoProfile -File tests\Smoke.ps1 -Executable .\dist\win-x64\Precue.exe
```

The smoke tests generate benign fixtures. After publishing, build the installer
with Inno Setup. [Inno Setup downloads](https://jrsoftware.org/inno-setup/downloads)

```powershell
ISCC.exe installer.iss
```

Windows CI builds the standalone scanner, tests the installed copy, and checks
that uninstall removes Precue's Explorer actions. Successful runs upload the
installer and checksum as a workflow artifact. [Windows CI workflow](.github/workflows/windows.yml)

## Troubleshooting

If **Scan with Precue** is missing, check **Show more options** in Explorer's
compact menu and confirm Precue is installed for the current Windows account.
If a scan is incomplete, make the file available locally and check the limits
and skipped content above. When reporting an unexpected result, include the
Precue version, file type, and result text. Keep private projects and paths out
of public reports.
