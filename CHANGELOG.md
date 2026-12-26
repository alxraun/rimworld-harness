# Changelog

Notable changes to RimWorldHarness. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), versions follow
[Semantic Versioning](https://semver.org/). `scripts/release.py` publishes the
section of the released version as the GitHub release notes.

## [Unreleased]

### Added

- SteamCMD: import a saved session from `RWH_STEAM_CONFIG_FILE` (a `config.vdf`)
  on every platform.
- `--steam-username NAME` / `RWH_STEAM_USERNAME`: the account whose saved
  SteamCMD session to use for the game download; available on `init`, `run` and
  `update-mods`.
- Skill `Lib`: helper `.csx` modules for common scripting needs (snapshots,
  waiting, pawns and things), loaded with an explicit `#load`.
- Progress stage lines on stderr for `run`, `status` and `stop`, hidden with
  `--quiet`; `exec` stays silent without `-v`.
- `install.ps1 -NoPathUpdate`: install without changing the user PATH.
- Local mod sync filters: `mods.<id>.include` / `exclude` limit what a `path`
  source copies into the stand. `.git` and `.rwh` are always skipped.

### Changed

- Names follow .NET conventions: projects, assemblies and namespaces are `Rwh`,
 `Rwh.Protocol`, `RwhRuntime` and `RwhRuntime.Scripting`; the Windows install
  directory is `%LOCALAPPDATA%\Programs\Rwh`. Prose keeps `RWH`, the command is
  `rwh`, environment variables stay `RWH_*`.
- Steam authorization is now explicit: Workshop downloads are anonymous by
  default, the game download needs `--steam-username` or an imported
  `config.vdf`, and RWH never reads Steam configuration on its own.
  `STEAM_AUTH_REQUIRED` explains what is missing. Combining an account name with
  an imported config, or using `RWH_STEAM_CONFIG_BASE64` on Windows, is
  `INVALID_CONFIG`.
- A flat game directory on macOS is accepted when no `.app` bundle is present.
- Workspace and mod sync copy files faster.
- Untrusted inputs are validated more strictly across the board: sandbox file
  access on all three platforms goes through a shared safe-file layer, the
  runtime IPC rejects malformed message frames, and archives installed from
  GitHub Releases are downloaded over HTTPS with size and entry-count limits.
- The installers validate their arguments (repository, version) and accept
  prerelease tags.
- Development is simpler: `dotnet build` is enough before running the checks;
  E2E fixture dependencies are prepared on demand and runtime packaging lives in
  MSBuild.

### Fixed

- SteamCMD on Windows: a fresh copy updates itself on its first run; the import
  now repeats the initialization instead of reporting `SOURCE_UNAVAILABLE`. A
  session directory left by an interrupted run is cleaned up on the next import.
- `init` no longer touches `.gitignore` outside a git repository or without
  `git` on PATH, warns about a tracked `.rwh/`, and no longer breaks consent
  checking when `git` is missing.
- The packaged Skill library failed to load on Windows; `INTERNAL_ERROR` now
  prints the full trace.
- Concurrent writes of `run.json` by the supervisor and a `stop` request could
  crash the supervisor; each write now stages its own temporary file.
- A `stop` issued while the game was still starting gave the runtime one
  shutdown attempt and force-killed the game when it was not listening yet; the
  supervisor now retries graceful shutdown until the stop deadline.
- Failed writes of run state no longer leave a half-replaced file behind on
  Windows: an interrupted rename is retried instead of deleting the previous
  snapshot.
- E2E checks were hardened across platforms: sandbox refusals block the affected
  scenarios instead of failing them, the quick-run readiness margin tolerates load,
  and known benign vanilla headless log noise no longer fails an otherwise green
  run.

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
