# Changelog

Notable changes to RimWorldHarness. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), versions follow
[Semantic Versioning](https://semver.org/). `scripts/release.py` publishes the
section of the released version as the GitHub release notes.

## [Unreleased]

### Added

- SteamCMD import from `RWH_STEAM_CONFIG_FILE` (path to `config.vdf`) on every platform.
- `install.ps1 -NoPathUpdate`: install without changing the user PATH.
- `--steam-username NAME` and `RWH_STEAM_USERNAME`: the Steam account name whose
  saved SteamCMD session to use for the game download. Available on `init`, `run`
  and `update-mods`.

### Changed

- Names follow .NET conventions: projects, assemblies and namespaces are `Rwh`,
 `Rwh.Protocol`, `RwhRuntime` and `RwhRuntime.Scripting`; the Windows install
  directory is `%LOCALAPPDATA%\Programs\Rwh`. Prose keeps `RWH`, the command is
  `rwh`, environment variables stay `RWH_*`.
- `RWH_STEAM_CONFIG_BASE64` is refused on Windows with `INVALID_CONFIG`: a Windows
  environment value cannot carry a real `config.vdf`. Setting both variables is
  `INVALID_CONFIG` everywhere.
- Workshop items download anonymously unless `--steam-username` or an imported
  `config.vdf` is given; the game download requires one of them. RWH no longer reads
  Steam or SteamCMD configuration files on its own. `STEAM_AUTH_REQUIRED` names the
  reason (no saved session, Steam Guard, no subscription) and the ways to sign in;
  an account name together with an imported config is `INVALID_CONFIG`.

### Fixed

- A temporary SteamCMD session directory (holding the imported `config.vdf`) left
  behind by an interrupted run is removed on the next import; directories of
  running imports are kept.
- SteamCMD import on Windows: a fresh copy updates itself and exits 7 on its first
  run; RWH now repeats the initialization instead of reporting `SOURCE_UNAVAILABLE`.
- The supervisor and a `stop` request could write `run.json` at once and share one
  temporary file; one writer failed and the supervisor exited. Each write now uses
  its own temporary file before the atomic replace.

## [0.1.0] - 2026-12-22

First public release.

### Added

- `rwh` CLI: `init`, `run`, `status`, `stop`, `exec`, `update-mods`, `reset`,
  `clean` with plain and `--json` output, stable error codes and exit codes.
- Supervisor owning one Run at a time with numbered Run history, hooks
  (`beforeRun`, `afterStop`), crash recovery and live `Player.log`.
- Sandboxed game process on Linux (Bubblewrap); Windows AppContainer and macOS
  Seatbelt sandboxes are experimental.
- In-game Runtime: run C# against loaded mods, `WaitFrames`/`WaitTicks`, mouse and
  keyboard input, screenshots, Dubs Performance Analyzer profiling, cooperative
  cancellation and `EXEC_BUSY`/`EXEC_TIMEOUT` handling.
- Mod dependencies from local paths, Steam Workshop (SteamCMD) and GitHub Releases
  with checksum verification and load-order resolution.
- Offline help: a one-screen root, a dedicated page per command, `rwh --help cli`,
  `configuration` and `cs-scripting`, and `rwh --version`.
- Project-local agent Skill installed by `init` under `.agents/skills/rwh/`.
- Distribution: self-contained binaries for Linux x86-64, Windows x64, macOS
  x86-64 and arm64 on GitHub Releases with `checksums.txt`, shell and PowerShell
  installers (with `--uninstall` / `-Uninstall`), and `scripts/release.py`.
- Stands seed `Prefs.xml` with Dev Mode, background running and windowed mode on
  `init` and `reset`; later preference changes persist until the next reset.

[0.1.0]: https://github.com/alxraun/rimworld-harness/releases/tag/v0.1.0
