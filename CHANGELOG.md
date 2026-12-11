# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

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

[Unreleased]: https://github.com/lazybuttalented/DisplayDeck/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/lazybuttalented/DisplayDeck/releases/tag/v1.0.0
