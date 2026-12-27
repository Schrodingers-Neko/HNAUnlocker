# HNAUnlocker

[![GitHub Release](https://img.shields.io/github/v/release/Schrodingers-Neko/HNAUnlocker?color=3b82f6&logo=github)](https://github.com/Schrodingers-Neko/HNAUnlocker/releases/latest)
[![CI](https://github.com/Schrodingers-Neko/HNAUnlocker/actions/workflows/build.yml/badge.svg)](https://github.com/Schrodingers-Neko/HNAUnlocker/actions/workflows/build.yml)
[![License: GPL-3.0](https://img.shields.io/badge/License-GPL--3.0-10b981.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows-0078D6?logo=windows)](https://github.com/Schrodingers-Neko/HNAUnlocker/releases/latest)

[简体中文](README.md) · English

An FPS unlocker for **Honkai: Nexus Anima** (`NexusAnima.exe`), adapted from [L1angYun/HSRUnlocker](https://github.com/L1angYun/HSRUnlocker) under GPL-3.0.

> Unofficial tool: modifying the game process may violate the game's terms of service and put your account at risk.

## Download and requirements

Download the latest `HNAUnlocker-version-win-x64-Setup.exe` from [GitHub Releases](https://github.com/Schrodingers-Neko/HNAUnlocker/releases) (verify SHA-256 against `SHA256SUMS.txt`). Requires Windows 10 22H2 (build 19045) or later (x64) and administrator privileges. Setup bundles .NET 10 and the Windows App SDK runtime, so installation requires no runtime downloads.

## Use

1. Run the installer and open the app from its shortcut. On first launch it scans for `NexusAnima.exe` (auto-saves a single match, prompts if multiple are found, or lets you browse manually).
2. Configure your target FPS and options, then click **Launch game** or **Connect to game** to attach to a running client. Before launching a new game process, choose its window mode and resolution on Home. If the fixed resolution is unavailable, the launch uses the primary screen's current resolution.
3. Click **Stop and restore** to end the session and restore patches while the game keeps running. Click **End game** and confirm to restore changes and close the game. Double-click the tray icon to restore a minimized window.

## Features

- **Frame rate and camera** controls include a 10–240 FPS cap, FOV adjustment, and character anti-fade.
- **Display at launch** lets you choose a window mode and use the game's resolution, the primary screen's resolution, or a supported fixed resolution.
- **End game** warns that unsaved progress will be lost, then restores changes and closes the game after confirmation.
- **Create desktop shortcut** on Home saves the current frame rate, FOV, anti-fade, window mode, and resolution.
- **Updates and diagnostics** include GitHub Releases update checks and sanitized TXT reports from **Activity log** or error notices (see [SECURITY.md](SECURITY.md) for security reports).
- Mobile UI is unavailable in the current PC beta because launching in mobile mode shows no touch interface.

## Command line

```powershell
HNAUnlocker.exe --launch --fps 144 --anti-fade on
```

| Option | Effect |
|---|---|
| `--launch` | Launch the game and unlock it (connects if it is already running) |
| `--attach` | Connect to a running game |
| `--fps <10–240>` | Frame rate cap |
| `--fov <-60–60>` | FOV adjustment in degrees (decimals and exponents such as `1e-05` accepted) |
| `--anti-fade on\|off` | Prevent character fading |
| `--window-mode default\|fullscreen\|windowed` | Use the game's window mode, full screen, or a window at launch |
| `--resolution default\|screen\|<width>x<height>` | Use the game's resolution, the primary screen's resolution, or a fixed size at launch |
| `--game <path>` | Full path to the `NexusAnima.exe` to use |
| `--stop` | Stop the running session, restore the game and close that instance; must be alone |
| `--end-game` | Stop the session, restore and end the game, then close that instance. Must be used alone |
| `--help` | Show the options in a window |
| `-- <args>` | Everything after `--` is passed to `NexusAnima.exe` when the tool launches it |

For launchers and scripts, see the [full command-line reference](docs/command-line.en.md).

## Development

```powershell
dotnet build .\gui\HNAUnlocker.csproj -c Release -r win-x64
dotnet run   --project .\tests\HNAUnlocker.Tests\HNAUnlocker.Tests.csproj -c Release
```

See [Contributing](CONTRIBUTING.md#english) for full build, test, and release steps, and [docs/HNA-Internals.md](docs/HNA-Internals.md) for technical internals.

## License & attribution

Derived from [L1angYun/HSRUnlocker](https://github.com/L1angYun/HSRUnlocker) and licensed under [GPL-3.0-only](LICENSE); see [Third-party notices](THIRD_PARTY_NOTICES.md) for dependencies. Developed with AI assistance and not independently security audited.
