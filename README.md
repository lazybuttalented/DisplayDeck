# DisplayDeck

[![Build](https://github.com/lazybuttalented/DisplayDeck/actions/workflows/build.yml/badge.svg)](https://github.com/lazybuttalented/DisplayDeck/actions/workflows/build.yml)
[![Release](https://img.shields.io/github/v/release/lazybuttalented/DisplayDeck?include_prereleases)](https://github.com/lazybuttalented/DisplayDeck/releases)
[![Downloads](https://img.shields.io/github/downloads/lazybuttalented/DisplayDeck/total)](https://github.com/lazybuttalented/DisplayDeck/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D6)

English | [简体中文](README_ZH.md)

A lightweight, native Windows multi-monitor scene switcher and profile manager built with **.NET 9 WPF** and the **Windows CCD (`SetDisplayConfig`) API** — zero third-party NuGet dependencies.

Designed for multi-monitor desks, high-refresh HDR gaming monitors, laptops with external displays, vertical side screens, and hybrid dGPU + iGPU / IP-KVM setups.

![DisplayDeck main window](docs/screenshots/main.png)

<table>
  <tr>
    <td><img src="docs/screenshots/minimal.png" alt="Minimal Mode"></td>
    <td><img src="docs/screenshots/monitors.png" alt="Live display inspector"></td>
    <td><img src="docs/screenshots/rollback.png" alt="15-second auto-rollback"></td>
  </tr>
  <tr>
    <td align="center">Minimal Mode</td>
    <td align="center">Display Inspector</td>
    <td align="center">15s Auto-Rollback</td>
  </tr>
</table>

---

## Download

Grab the latest build from the [**Releases**](https://github.com/lazybuttalented/DisplayDeck/releases) page:

| Package | Size | Requirements |
|---------|------|--------------|
| `DisplayDeck.exe` | ~71 MB | **None** — standalone single EXE, download and double-click directly (recommended) |
| `DisplayDeck-vX.Y.Z-win-x64-portable.zip` | ~71 MB | **None** — same self-contained single EXE packaged in a ZIP |
| `DisplayDeck-vX.Y.Z-win-x64-net9.zip` | Small | [.NET 9 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/9.0) must be installed |

Run `DisplayDeck.exe` directly (or unzip a ZIP package anywhere, e.g. `D:\Tools\DisplayDeck\`). No installer, no admin rights required. Verify downloads against `SHA256SUMS.txt` if desired.

> [!NOTE]
> **Windows SmartScreen warning:** release binaries are not code-signed, so on first launch Windows may show
> *"Windows protected your PC"*. Click **More info → Run anyway**. You can also right-click the downloaded ZIP →
> **Properties → Unblock** before extracting. If you'd rather not trust a binary, [build from source](#build-from-source).

### Where are my profiles stored?

- **Portable mode (default):** `data\` next to `DisplayDeck.exe` — move the folder and your profiles come with it.
- **Fallback:** if that folder isn't writable (e.g. under `C:\Program Files`), DisplayDeck uses `%APPDATA%\DisplayDeck\`.

The folder contains `profiles.json`, `settings.json` and `displaydeck.log`. If a file ever becomes unreadable,
it is preserved as `*.corrupt-<timestamp>.json` instead of being overwritten.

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
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)

### Build

```powershell
dotnet build DisplayDeck.csproj -c Release
```

Or open `DisplayDeck.sln` in Visual Studio 2022 / JetBrains Rider.

The compiled framework-dependent output is placed in `bin\Release\net9.0-windows\` (requires the whole folder plus the .NET 9 Desktop Runtime if copied to another PC).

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

Push a version tag (`v1.0.0`, etc.) to trigger the included GitHub Actions workflow (`.github/workflows/release.yml`), which automatically publishes a lightweight `.NET 9` ZIP, a self-contained portable single-file EXE ZIP and `SHA256SUMS.txt`. Every push / pull request is also built by `.github/workflows/build.yml`.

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
