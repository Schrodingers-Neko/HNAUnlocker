# HNAUnlocker

[![GitHub Release](https://img.shields.io/github/v/release/Schrodingers-Neko/HNAUnlocker?color=3b82f6&logo=github)](https://github.com/Schrodingers-Neko/HNAUnlocker/releases/latest)
[![CI](https://github.com/Schrodingers-Neko/HNAUnlocker/actions/workflows/build.yml/badge.svg)](https://github.com/Schrodingers-Neko/HNAUnlocker/actions/workflows/build.yml)
[![License: GPL-3.0](https://img.shields.io/badge/License-GPL--3.0-10b981.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows-0078D6?logo=windows)](https://github.com/Schrodingers-Neko/HNAUnlocker/releases/latest)

[简体中文](README.md) · English

An FPS unlocker for **Honkai: Nexus Anima** (`NexusAnima.exe`), adapted from [L1angYun/HSRUnlocker](https://github.com/L1angYun/HSRUnlocker) under GPL-3.0. Supports a 10–240 FPS cap, FOV adjustment, and character anti-fade.

## Download and launch

Download the latest `HNAUnlocker-version-win-x64-Setup.exe` from [GitHub Releases](https://github.com/Schrodingers-Neko/HNAUnlocker/releases) (verify SHA-256 against `SHA256SUMS.txt`). Requires Windows 10 22H2 (build 19045) or later (x64) and administrator privileges. Setup bundles .NET 10 and the Windows App SDK runtime, so installation requires no runtime downloads.

1. Run the installer and open the app from its shortcut. On first launch it scans for `NexusAnima.exe` (auto-saves a single match, prompts if multiple are found, or lets you browse manually).
2. Configure your target FPS and options, then click **Launch game** or **Connect to game** to attach to a running client.
3. Click **Stop and restore** to end the session and restore patches while the game keeps running. Double-click the tray icon to restore a minimized window.

## Features

- **Frame rate & camera**: 10–240 FPS cap, FOV delta, and anti-fade (prevents character dithering at low camera angles and close distances), resolved dynamically without hardcoded version offsets.
- **End game** asks you to confirm that unsaved progress will be lost, then restores changes and closes the game.
- **Display at launch**: Choose the window mode and resolution on Home. These settings apply when starting a new game process. Use the game's resolution, the primary screen's current resolution, or a supported fixed mode. If the fixed mode is unavailable, the launch uses the primary screen's current resolution.
- **Mobile UI (disabled).** The current PC beta (0.75) starts normally with `-is_cloud 1 -platform_type CLOUD_WEB_TOUCH`, with or without the platform override. Touch controls do not appear, and the cause is unknown.
- **Command line & desktop shortcuts**: Start the tool with options such as `HNAUnlocker.exe --launch --fps 144 --anti-fade on`. Values apply to that run only and never change saved settings; `--help` lists every option, and anything after `--` is passed to `NexusAnima.exe` when the tool launches it. If the tool is already open, the options are handed to that window. **Create desktop shortcut** on Home saves the current frame rate, FOV, anti-fade, window mode, and resolution as a shortcut and skips it if an identical one exists; each shortcut launch asks for administrator permission. Launchers can also run it headless and read a status file; see [Command line](#command-line).
- **Updates & diagnostics**: Built-in update checks via GitHub Releases; export a sanitized TXT diagnostic report (without paths or PIDs) from **Activity log** or error notices when filing [GitHub Issues](https://github.com/Schrodingers-Neko/HNAUnlocker/issues) (see [SECURITY.md](SECURITY.md) for security reports).

## Command line

All options are case-insensitive and accept `--name value` or `--name=value`. An invalid command line is rejected as a whole: in window mode the window shows why, and in machine mode (`--headless`, `--stop`, `--end-game`, `--version`, `--capabilities`) the reason goes to stderr with exit code 2. Values apply to the current run only and are never saved. Text on stdout and stderr is UTF-8, and child processes such as the game never inherit those handles, so a caller reading them sees end-of-file when HNAUnlocker exits.

| Option | Since | Effect |
|---|---|---|
| `--launch` | 0.3.0 | Launch the game and unlock it (connects if it is already running) |
| `--attach` | 0.3.0 | Connect to a running game |
| `--fps <10–240>` | 0.3.0 | Frame rate cap |
| `--fov <-60–60>` | 0.3.0 | FOV adjustment in degrees (decimals and exponents such as `1e-05` accepted) |
| `--anti-fade on\|off` | 0.3.0 | Prevent character fading |
| `--exit-with-game on\|off` | 0.3.0 | Close the tool when the game exits |
| `--game <path>` | 0.3.0 | Full path to the `NexusAnima.exe` to use |
| `--minimized` | 0.3.0 | Start in the tray (no effect with `--headless`) |
| `--help` | 0.3.0 | Show the options in a window |
| `-- <args>` | 0.3.0 | Everything after `--` is passed to `NexusAnima.exe` when the tool launches it |
| `--version` | 0.4.0 | Print the version (e.g. `0.4.0`) to stdout and exit; must be alone |
| `--capabilities` | 0.4.0 | Print supported options, formats and exit codes as JSON and exit; must be alone |
| `--headless` | 0.4.0 | No window or tray icon; needs `--launch` or `--attach`; exits when the game exits |
| `--status-file <path>` | 0.4.0 | With `--headless`: keep a JSON status file up to date (full path) |
| `--timeout <10–3600>` | 0.4.0 | With `--headless`: seconds from start until the frame-rate cap must be applied (default 180) |
| `--stop` | 0.4.0 | Stop the running session, restore the game and close that instance; must be alone |
| `--end-game` | 0.6.0 | Stop the session, restore and end the game, then close that instance. Must be used alone |
| `--window-mode default\|fullscreen\|windowed` | 0.6.0 | Use the game's window mode, full screen, or a window at launch |
| `--resolution default\|screen\|<width>x<height>` | 0.6.0 | Use the game's resolution, the primary screen's resolution, or a fixed size at launch |

`--version` and `--capabilities` never need administrator rights, never start the UI and never touch the game or the settings. Everything else needs an elevated process: window mode shows a UAC prompt when started unelevated, while machine mode never prompts and exits with code 8 instead.

### Running instance

Only one HNAUnlocker runs per Windows session (mutex `HNAUnlocker`). A second invocation hands its command line to the running instance over a named pipe that only elevated processes can open, waits for the answer and exits with that instance's result:

- **Window instance:** values are applied as if changed in the window; `--launch`/`--attach` start a session unless one is already running (then exit 7); `--stop` restores and closes the window (exit 0, or 5 if restoration failed); `--headless` is refused with exit 7.
- **Headless instance:** `--fps`, `--fov`, `--anti-fade` (applied live, exit 0) and `--stop` (restores, then the headless process exits; the caller gets 0 or 5) are accepted. Since 0.5.0, another `--headless --launch`/`--attach` for the same game (same `--game`, or none) is not a second session: its values are applied and it exits 0; one for a different game is refused with 7. While the session is degraded every forwarded command is answered at once with 10.
- `--end-game` works with window and headless instances. After restoring the game, it asks the attached game process to close. If the game is still running after 15 seconds, the tool forcibly ends it and logs the action. The game stays open if restoration fails.
- `--stop` or `--end-game` with no running instance exits 9.

### Headless mode

`HNAUnlocker.exe --headless --launch --game <path> --fps 144 --status-file C:\…\status.json --timeout 180 [-- <game args>]`

The process launches the game, or with `--attach` connects to one that is already running (for example opened by the official launcher), applies the patches and stays until the game exits. `--attach` uses the running `NexusAnima.exe` whose path matches `--game`; with several matches it takes the newest and logs its PID, and with none it exits 3 at once. A game that is still loading is waited for within `--timeout`.

Every wait is bounded: if the frame-rate cap is not applied within `--timeout` seconds the session is stopped and the process exits with code 4. Success (exit 0) is only reported when the frame-rate cap was applied. FOV and anti-fade are reported per feature in the status file; a feature that is unavailable for this game build does not stop the session. Killing the process skips restoration, so end sessions with `--stop`.

**Losing access (0.5.0).** When a read or write on the game fails, the cause is recorded: the game exited, the process handle lost its rights, the memory page's protection changed or it was released, or the value is no longer what was patched. If the handle lost its rights, HNAUnlocker opens the process once more with the same rights through the same documented call, after 1, 2, 5 and 10 seconds (about 18 s in all, once per session). If that works it checks every patch, re-applies only what is missing and carries on; otherwise the session fails. Nothing else is tried to regain access.

**Degraded (0.5.0).** If restoring after a failure or a stop does not succeed while the game runs, the session becomes `degraded`: the status file stays non-final, lists what is still in the game under `leftover`, and restoring is retried after 1, 2, 5 and 10 s, then every 30 s. Forwarded commands get exit code 10 at once. The process exits only when restoring completes (exit 0 if it was asked to stop, otherwise 5 with `"restoreComplete": true`) or when the game exits (5, the patches end with the game).

**Leftover patches (0.5.0).** If the game already holds an anti-fade wrapper left by an earlier session of this version, it is recognised byte for byte and taken over instead of installed a second time, and reported under `adopted`. Anything else at that entry is left untouched and anti-fade is reported unavailable. A frame-rate cap left by an earlier session is simply overwritten; its original value is then unknown, so stopping restores the value found at attach time.

### Status file (format 2)

Written atomically (a temporary file in the same folder is renamed over the old one) whenever something changes. `"final": true` means only that this process is about to exit; it is written once, last. The file is not deleted. Format 2 (0.5.0) adds the `degraded` state, `leftover`, `adopted`, `restoreComplete` and the structured fields of `error`; `--capabilities` reports the format as `statusFormat`.

```json
{
  "format": 2,
  "app": "HNAUnlocker",
  "version": "0.5.0",
  "pid": 1234,
  "sequence": 7,
  "updated": "2026-11-28T08:00:00.000Z",
  "state": "applied",
  "final": false,
  "exitCode": null,
  "gamePid": 5678,
  "fps": { "requested": 144, "applied": 144 },
  "fov": { "requested": 5, "applied": 5, "status": "active", "error": null },
  "antiFade": { "requested": true, "applied": true, "status": "active", "error": null },
  "leftover": [],
  "adopted": ["antiFade"],
  "restoreComplete": null,
  "error": null,
  "message": "…"
}
```

A degraded session's error looks like this:

```json
"error": {
  "code": "access-lost",
  "cause": "handle-access-lost",
  "win32": 5,
  "operation": "read",
  "feature": "frameCap",
  "address": "UnityPlayer.dll+0x1A2B3C",
  "message": "…"
}
```

- `state`: `starting`, `waiting-for-game`, `attached` (game opened, waiting for it to load), `applied`, `stopping`, `stopped`, `game-exited`, `error` or `degraded` (patches still in the running game, restoring is being retried).
- `leftover`: features still patched in the game because restoring them failed (`frameCap`, `fov`, `antiFade`). `adopted`: features taken over from an earlier session. `restoreComplete`: `true` when everything was restored after a failure, `null` when not applicable.
- `fov.status` / `antiFade.status`: `off`, `pending`, `active` or `unavailable` (then `error` explains why). `applied` is `null` while the value is not confirmed.
- `error`: `null`, or an object with `code` (an exit-code name, or the finer `attach-failed`, `restore-incomplete` or `access-lost`), `cause` (`process-exited`, `handle-access-lost`, `page-protection-changed`, `page-released`, `value-changed` or `unknown`; `null` when not about memory access), `win32`, `operation` (`read`, `write`, `restore`), `feature` (`frameCap`, `fov`, `antiFade`), `address` (module + offset) and a localized `message`.
- `exitCode`: set in the final snapshot only. `sequence` increases with every write.

### Exit codes

These values are stable; new codes are only ever added.

| Code | Name | Meaning |
|---|---|---|
| 0 | `ok` | Success (or the window closed normally) |
| 1 | `internal-error` | Unexpected error |
| 2 | `bad-arguments` | Invalid command line |
| 3 | `game-not-found` | Game path missing or invalid, no running game to attach to, or the game could not be started |
| 4 | `timeout` | The game did not appear or load in time |
| 5 | `patch-failed` | Attaching, patching, restoring or ending the game failed |
| 6 | `unsupported-game` | The frame-rate cap could not be located in this game build |
| 7 | `refused` | The running instance refused or did not answer the forwarded command |
| 8 | `not-elevated` | Administrator rights are required |
| 9 | `not-running` | `--stop` or `--end-game` with no running instance |
| 10 | `session-degraded` | Answer to a forwarded command while patches wait for restoration (0.5.0) |

`--capabilities` also lists `features` with the version each appeared in (`attach-running-game`, `adopt-leftover-patches`, `forward-to-attached-session`, `reopen-on-access-lost` and `degraded-state` since 0.5.0).

## Development

```powershell
dotnet build .\gui\HNAUnlocker.csproj -c Release -r win-x64
dotnet run   --project .\tests\HNAUnlocker.Tests\HNAUnlocker.Tests.csproj -c Release
```

See [Contributing](CONTRIBUTING.md#english) for full build, PowerShell/Inno Setup test, and release steps, and [docs/HNA-Internals.md](docs/HNA-Internals.md) for technical internals.

## License & attribution

Derived from [L1angYun/HSRUnlocker](https://github.com/L1angYun/HSRUnlocker) and licensed under [GPL-3.0-only](LICENSE); see [Third-party notices](THIRD_PARTY_NOTICES.md) for dependencies. Developed with AI assistance and not independently security audited.

> Unofficial tool: modifying the game process may violate the game's terms of service and put your account at risk.
