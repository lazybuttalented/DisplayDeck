# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.2.0] - 2026-12-19

### Added

- Edit desktop wallpapers in layers. Load current wallpapers, reorder images, snap to monitor edges and preview a composition across screens.
- Align displays with on-screen rulers. Press and hold for 0.1-tick adjustments.
- Optionally reload monitor color profiles when DisplayDeck starts with Windows.

### Fixed

- Start the 15-second rollback timer as soon as Windows accepts a layout change. Handle timeouts, errors and exit requests during confirmation.
- Avoid selecting a profile with a different refresh rate or an ambiguous match. Check display identity before restoring HDR.
- Keep the last brightness adjustment during hardware readback. Report partial results for monitor settings and wallpapers.
- Preserve wallpaper edits during a slow reload and avoid removing images still in use.
- Detect conflicting imported shortcuts and ICC files with identical names but different contents. Offer a retry if settings cannot be saved.

## [1.1.2] - 2026-12-14

### Fixed

- Restore saved refresh rates and scaling more reliably, match identical monitors individually and retry display queries when the configuration changes.
- Handle malformed ICC gamma data safely and map brightness to each monitor's actual DDC/CI range.
- Reject conflicting global shortcuts and prevent repeated triggers when a key is held. F1–F24 can still be used without modifiers.
- Keep command-line operations non-interactive, log unhandled exceptions and reduce the risk of freezes when Windows preferences change.
- Select the initial language from Windows display settings. Use native shortcuts and a dedicated elevated action for ICC installation.

## [1.1.1] - 2026-12-12

- Synchronize the uninstall smoke test with its helper process before moving the executable. The v1.1.0 release job timed out before uploading binaries.
- No changes to the installer or application behavior from v1.1.0.

## [1.1.0] - 2026-12-12

- Target .NET 10 for Windows x64 and show the build version from the header icon or --version.
- Add a bilingual setup wizard with a welcome screen, interface mode selection, per-user and all-users installation, offline portable extraction and uninstall support.
- Leave launch at startup off by default. Offer desktop shortcuts for installed and portable copies.
- Close the matching app during uninstall and offer to keep profiles and settings.
- Serialize configuration replacements, preserve invalid files and commit profile edits after successful saves.
- Reject stale monitor probes and bound the wait for incomplete instance activation messages.

## [1.0.0] - 2026-12-11

### Added
- One-click display scene switching via Windows CCD (`SetDisplayConfig`) API: resolution, refresh rate,
  rotation, primary display, cloning (incl. cross-adapter dGPU + iGPU clones) and per-monitor HDR.
- 15-second confirmation dialog with automatic rollback.
- Optional per-profile brightness (DDC/CI, laptop WMI) and ICM/ICC color profile linkage.
- System tray residency, single-instance activation, launch at Windows startup.
- Per-profile global hotkeys and window-cycling hotkey; hotplug auto-refresh.
- Live display inspector (DDC/CI brightness, HDR toggle, ICM/ICC loader).
- Pinned quick-switch bar, proportional topology previews, universal system presets.
- Bilingual UI (EN / 中文), Light / Dark / System themes, Minimal Mode.
- JSON import/export and headless CLI (`--apply`, `--mode`, `--minimized`).
- Corrupt `profiles.json` / `settings.json` files are preserved as `*.corrupt-<timestamp>.json` instead of being overwritten;
  all saves are atomic.
- Automatic fallback to `%APPDATA%\DisplayDeck` when the folder next to the executable isn't writable.

[Unreleased]: https://github.com/lazybuttalented/DisplayDeck/compare/v1.2.0...HEAD
[1.2.0]: https://github.com/lazybuttalented/DisplayDeck/releases/tag/v1.2.0
[1.1.2]: https://github.com/lazybuttalented/DisplayDeck/releases/tag/v1.1.2
[1.1.1]: https://github.com/lazybuttalented/DisplayDeck/releases/tag/v1.1.1
[1.1.0]: https://github.com/lazybuttalented/DisplayDeck/tree/v1.1.0
[1.0.0]: https://github.com/lazybuttalented/DisplayDeck/releases/tag/v1.0.0
