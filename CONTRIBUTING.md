# Contributing to DisplayDeck

Thanks for your interest in improving DisplayDeck! Issues and pull requests are welcome in English or Chinese (欢迎使用中文或英文提交 Issue / PR)。

## Reporting bugs

Please use the **Bug report** issue template and include:

- Windows version (e.g. Windows 11 24H2, build 26100)
- GPU(s) and driver version (especially for dGPU + iGPU hybrid setups)
- Monitor models and how they're connected (HDMI / DP / USB-C / dock / KVM)
- The relevant part of `displaydeck.log`
  - Portable mode: `data\displaydeck.log` next to `DisplayDeck.exe`
  - Otherwise: `%APPDATA%\DisplayDeck\displaydeck.log`
- If a profile fails to apply, attaching the exported profile JSON helps a lot
  (it contains monitor model names / device paths — redact if you prefer).

## Development setup

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows 10/11 x64.
2. Open `DisplayDeck.sln` in Visual Studio 2026 / Rider, or build from the CLI:

   ```powershell
   dotnet build DisplayDeck.csproj -c Debug
   ```

3. Run `bin\Debug\net10.0-windows\DisplayDeck.exe`.

> [!WARNING]
> DisplayDeck calls `SetDisplayConfig` and changes your real display layout. Keep the
> 15-second confirmation enabled while testing so a bad layout automatically rolls back.

## Pull request guidelines

- Keep PRs focused — one feature or fix per PR.
- The project intentionally has **zero third-party NuGet dependencies**; please discuss in an issue before adding one.
- CI builds with `-warnaserror`, so make sure `dotnet build -c Release -warnaserror` passes locally.
- Follow the existing code style (`.editorconfig`: file-scoped namespaces, 4-space indent, Allman braces).
- **All user-visible strings must go through `L10n`** (`Services/Localization.cs`) with both Chinese and English text.
- Test on at least one multi-monitor configuration if you touch `DisplayEngine` / `MonitorControlService`,
  and describe your test hardware in the PR.
- Update `CHANGELOG.md` under the `Unreleased` section.

## Project layout

See the **Architecture** section in [README.md](README.md).

## Releasing (maintainers)

1. Update `<Version>` in `DisplayDeck.csproj` and move `Unreleased` entries in `CHANGELOG.md` to the new version.
2. Tag and push: `git tag v1.2.3 && git push origin v1.2.3`.
3. GitHub Actions builds both ZIPs plus `SHA256SUMS.txt` and publishes the release.
   Tags containing a `-` (e.g. `v1.3.0-beta.1`) are published as pre-releases.

## License

By contributing, you agree that your contributions will be licensed under the [MIT License](LICENSE).

## Windows packaging checks

Use PowerShell 7 with the x64 .NET 10 SDK and Windows .NET Framework 4.8. The installer uses the system WPF runtime so it can start without modern .NET. Its two application payloads target .NET 10.

    dotnet run --project Tests/Checks.csproj -c Release
    ./Installer/Build.ps1
    powershell.exe -NoProfile -STA -File Tests/Installer.ps1

The installer checks extract to a fresh directory under artifacts. They do not modify HKLM or system shortcuts. Before publishing, use a clean x64 Windows VM to test UAC, the Microsoft runtime installer, standard installation, upgrading, uninstalling and reboot cleanup. Verify display topology, HDR, brightness and rollback on real hardware.
