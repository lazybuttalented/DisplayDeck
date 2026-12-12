# DisplayDeck

[![Build](https://github.com/lazybuttalented/DisplayDeck/actions/workflows/build.yml/badge.svg)](https://github.com/lazybuttalented/DisplayDeck/actions/workflows/build.yml)
[![Release](https://img.shields.io/github/v/release/lazybuttalented/DisplayDeck?include_prereleases)](https://github.com/lazybuttalented/DisplayDeck/releases)
[![Downloads](https://img.shields.io/github/downloads/lazybuttalented/DisplayDeck/total)](https://github.com/lazybuttalented/DisplayDeck/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D6)

English | [简体中文](README_ZH.md)

A lightweight, native Windows multi-monitor scene switcher and profile manager built with **.NET 10 WPF** and the **Windows CCD (`SetDisplayConfig`) API** — zero third-party NuGet dependencies.

Designed for multi-monitor desks, high-refresh HDR gaming monitors, laptops with external displays, vertical side screens, and hybrid dGPU + iGPU / IP-KVM setups.

![DisplayDeck main window](docs/screenshots/main-en.png)

<table>
  <tr>
    <td><img src="docs/screenshots/minimal-en.png" alt="Minimal Mode"></td>
    <td><img src="docs/screenshots/monitors-en.png" alt="Live display inspector"></td>
    <td><img src="docs/screenshots/rollback-en.png" alt="15-second auto-rollback"></td>
  </tr>
  <tr>
    <td align="center">Minimal Mode</td>
    <td align="center">Display Inspector</td>
    <td align="center">15s Auto-Rollback</td>
  </tr>
</table>

---

## Download

**[Download setup for Windows x64](https://github.com/lazybuttalented/DisplayDeck/releases/latest/download/DisplayDeck-Setup.exe)** · [All downloads and checksums](https://github.com/lazybuttalented/DisplayDeck/releases/latest)

| File | When to use it |
| --- | --- |
| `DisplayDeck-Setup.exe` (~73 MiB) | Recommended. Install DisplayDeck or extract an offline portable copy. |
| [DisplayDeck.exe](https://github.com/lazybuttalented/DisplayDeck/releases/latest/download/DisplayDeck.exe) or `*-portable.zip` | Run from a writable folder with .NET 10 included. |
| `*-net10.zip` (under 1 MB) | For PCs with the [.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/10.0). Keep the extracted files together. |

### Setup and first launch

Setup uses Chinese for Chinese Windows display languages and English otherwise. Select **Get started**, choose the regular or minimal interface, then pick an installation type. On the last page, choose the destination and whether to create a desktop shortcut.

| Welcome | Installation type |
| --- | --- |
| ![Welcome to DisplayDeck](docs/screenshots/welcome-en.png) | ![Three installation options](docs/screenshots/scopes-en.png) |

| Option | Default destination | Permissions |
| --- | --- | --- |
| Just for me (default) | `%LOCALAPPDATA%\Programs\DisplayDeck` | Normally no elevation in the default folder |
| All users | `%ProgramFiles%\DisplayDeck` | Administrator approval |
| Portable | Empty `DisplayDeck Portable` folder on the desktop | No elevation. Desktop shortcut is opt-in. |

The first two options use the shared runtime. If prompted, select **Get runtime**, run the Microsoft installer and return to setup. This step may require administrator approval. Select **Open DisplayDeck** when installation finishes. Launch at startup is off by default. Click the icon at the top left of the main window to see the version.

### Profiles, migration and removal

- **Installed copies** store each account’s data in `%APPDATA%\DisplayDeck` by default. A custom data folder is a fixed path and must be writable by its users.
- **Portable copies** use `data\` beside the executable and fall back to `%APPDATA%\DisplayDeck` if needed. To migrate, exit from the tray, back up both folders and copy `profiles.json` and `settings.json` to the new data folder. Setup does not migrate old profiles automatically.
- **Uninstall** from Windows Installed apps or run `Uninstall.exe`. It closes the matching instance. Confirmation deletes profiles, settings, backups and logs in the displayed folder by default. Select **Keep user files and settings** to retain them. The shared runtime stays installed. For portable copies, back up your data and delete the folder and shortcut.

> Release files are unsigned and Windows may show a SmartScreen prompt. Compare `Get-FileHash .\DisplayDeck-Setup.exe -Algorithm SHA256` with `SHA256SUMS.txt` from the same release.

---

## Features

- **1-Click Scene Switching & 15s Auto-Rollback Safety Net**: Capture any active display arrangement—resolution, refresh rate, portrait rotation, primary screen, monitor cloning (including hybrid dGPU + iGPU cross-adapter clones), and per-monitor HDR state—with an optional **15-second confirmation & automatic rollback dialog** to guard against accidental blank screens.
- **Brightness & ICM/ICC Profile Linkage**: Optionally capture and restore per-monitor hardware brightness and `.icm` / `.icc` color profiles alongside each display layout.
- **System Tray, Single-Instance & Startup Residency**: Single-instance activation brings the existing window to front instead of spawning duplicates. Supports minimizing to the Windows System Tray with a dynamic 1-click profile switching menu, plus optional **Launch at Windows Startup** (`--minimized`).
- **Per-Profile Global Hotkeys & Hotplug Auto-Refresh**: Assign an independent global hotkey (e.g. `Ctrl + Alt + 1`) to any custom profile (works even while minimized to tray), plus a global window-cycling hotkey (default `Ctrl + Alt + →`). Automatically refreshes topology via `WM_DISPLAYCHANGE` when monitors are plugged or unplugged.
- **Live Display Inspector (DDC/CI + Laptop WMI + ICM/ICC)**:
  - Smooth real-time hardware brightness via **DDC/CI** for external monitors with automatic retry and persisted ambient-light cap detection (including Ambient-Scaled vs Raw 1:1 mode toggle).
  - Native **WMI (`root\wmi`)** brightness fallback for built-in laptop panels (eDP / LVDS / Internal).
  - Per-monitor **HDR** toggle and **ICM / ICC color profile** loader with instant embedded `vcgt` gamma LUT application.
- **Pinned Quick-Switch Bar & Visual Topology Preview**: Pin up to 3 favorite profiles to the hero banner; every card renders a proportional centered layout diagram (`★` primary, `1|2` clone groups, portrait orientation, Hz & HDR).
- **Universal System Presets**: Built-in hardware-agnostic Windows modes (*Extend All Displays*, *Primary Display Only*, *Duplicate Displays*) work out of the box on any PC.
- **Bilingual UI (EN / 中文), Themes & Minimal Mode**: Instant Chinese/English toggle, GPU-crossfaded Light/Dark/System themes, and a sleek **Minimal Mode** with vertical profile cards, trailing `+` save card, mouse-wheel horizontal panning, and translucent edge fades.
- **Portable JSON Profiles & Headless CLI**: Export/import profiles as JSON and trigger switches silently from shortcuts, hotkeys, or Stream Deck.

---

## Compatibility & Known Limitations

| Feature | Requirement / Notes |
|---------|---------------------|
| Display layout switching | Windows 10 / 11 x64 (CCD API). Works with any GPU vendor. |
| Per-monitor HDR | Windows 10 1803+ (Windows 11 recommended) and an HDR-capable display/connection. |
| External monitor brightness | Requires **DDC/CI** support enabled in the monitor's OSD. Some docks, USB-C hubs, KVMs and DisplayLink adapters don't pass DDC/CI through. |
| Laptop panel brightness | Uses WMI (`root\wmi`); depends on the OEM driver exposing `WmiMonitorBrightnessMethods`. |
| ICM / ICC profiles | `vcgt` gamma LUT is applied immediately; some GPU drivers or HDR mode may override/ignore gamma ramps. |
| Cross-adapter (dGPU + iGPU) clone | Driver-dependent; DisplayDeck retries with several fallback strategies but some combinations may be rejected by Windows. |
| Profile matching | Monitors are matched by device path → connector UID → model ID → adapter/target ID. Changing ports/docks or using two identical monitor models may cause a profile to map to the wrong screen; re-save the profile with the card's **Update** action if that happens. |

The 15-second confirmation applies to switches made from the GUI. CLI switches (`--apply` / `--mode`) apply immediately without a rollback prompt.

---

## CLI Usage

Run `DisplayDeck.exe` headlessly without opening the GUI (bypasses the single-instance lock so shortcuts always work even while the GUI or tray is active):

```powershell
# Apply a saved custom profile by name or ID (also restores linked brightness/ICM if enabled)
DisplayDeck.exe --apply "Gaming HDR"

# Switch to universal Windows display topologies
DisplayDeck.exe --mode extend
DisplayDeck.exe --mode primary
DisplayDeck.exe --mode clone

# Start GUI silently in the system tray
DisplayDeck.exe --minimized
```

---

## Build from Source

### Prerequisites
- Windows 10 / Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

### Build

```powershell
dotnet build DisplayDeck.csproj -c Release
```

Or open `DisplayDeck.sln` in Visual Studio 2026 / JetBrains Rider.

The compiled framework-dependent output is placed in `bin\Release\net10.0-windows\` (requires the whole folder plus the .NET 10 Desktop Runtime if copied to another PC).

### Build the installer

```powershell
pwsh -NoProfile -File ./Installer/Build.ps1
# artifacts/DisplayDeck-Setup.exe
```

### Publish a Standalone Portable EXE

To build a single self-contained `DisplayDeck.exe` that runs directly on other Windows 10/11 (x64) PCs without installing .NET:

```powershell
dotnet publish DisplayDeck.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:DebugType=None `
  -p:DebugSymbols=false `
  -o publish/portable
```

The standalone executable is written to `publish\portable\DisplayDeck.exe` (use `-r win-arm64` for ARM64 Windows).

Push a version tag (`v1.1.0`, etc.) to trigger the included GitHub Actions workflow (`.github/workflows/release.yml`), which automatically publishes the setup wizard, a lightweight `.NET 10` ZIP, a portable EXE and ZIP and `SHA256SUMS.txt`. Every push / pull request is also built by `.github/workflows/build.yml`.

---

## Contributing

Bug reports, feature ideas and pull requests are welcome — see [CONTRIBUTING.md](CONTRIBUTING.md) and the [CHANGELOG](CHANGELOG.md).

---

## Architecture

```text
DisplayDeck/
├── .github/workflows/release.yml     # Automated CI build & GitHub Release packaging
├── .github/workflows/build.yml       # Push / PR build check (-warnaserror)
├── Assets/displaydeck.ico            # Multi-resolution application & tray icon
├── docs/screenshots/                 # README screenshots
├── Models/DisplayProfile.cs          # Saved display path, brightness/ICM & hotkey models
├── Services/
│   ├── DisplayEngine.cs              # Win32 CCD API (Query/SetDisplayConfig + HDR)
│   ├── MonitorControlService.cs      # DDC/CI + Laptop WMI brightness & WCS ICM/VCGT loader
│   ├── ProfileStore.cs               # JSON persistence, import/export, system presets
│   ├── WindowPlacementService.cs     # Multi-monitor positioning, Win32 hotkeys & taskbar-safe maximize
│   ├── SingleInstanceService.cs      # Named Mutex + IPC pipe window activation
│   ├── TrayService.cs                # System tray residency & dynamic profile switch menu
│   ├── StartupService.cs             # HKCU Run registry startup manager
│   ├── ThemeService.cs               # Light / Dark / System dynamic brushes & DWM attributes
│   ├── AnimationHelper.cs            # Centralized CubicEase / SineEase UI transitions
│   └── Localization.cs               # Runtime EN / ZH i18n dictionary & settings persistence
├── MainWindow.xaml                   # Main desktop workspace layout
├── MainWindow.xaml.cs                # Window lifecycle, WndProc (WM_DISPLAYCHANGE/HOTKEY), chrome
├── MainWindow.Workspace.cs           # Regular cards, profile CRUD, 15s rollback & brightness/ICM sync
├── MainWindow.Minimal.cs             # Minimal mode vertical cards & smooth wheel horizontal pan
├── MainWindow.Monitors.cs            # Live monitors inspector (DDC/CI, WMI, persisted cap, ICM)
├── MainWindow.Settings.cs            # Appearance, Tray, Startup, Safety Confirm & Hotkey settings
├── MainWindow.Hotkeys.cs             # Global Win32 hotkey registration & dispatch
├── SaveProfileDialog.xaml(.cs)       # Capture/edit modal, hotkey recorder & topology renderer
├── ConfirmSwitchDialog.xaml(.cs)     # 15-second safety confirmation & auto-rollback dialog
└── App.xaml(.cs)                     # Single-instance entry point & headless CLI dispatcher
```

## License

[MIT](LICENSE)
