# Changelog

Notable changes to RimWorldHarness. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), versions follow
[Semantic Versioning](https://semver.org/). `scripts/release.py` publishes the
section of the released version as the GitHub release notes.

## [0.2.2] - 2026-12-28

### Changed

- The Skill and `rwh --help cli` now advise sandboxed agents to request permission
  to run `rwh run` outside their sandbox in all modes, including `-NoWindow` and
  `-Headless`. Agents can use `rwh exec`, `rwh status` and `rwh stop` inside the sandbox.

### Fixed

- `rwh init` and `rwh reset` now set an initial window size of 1280×720 in
  `Prefs.xml` so RimWorld starts in windowed mode instead of falling back to
  fullscreen. Regression tests check both commands for windowed mode and explicit dimensions.

## [0.2.1] - 2026-12-27

### Added

- Set `RWH_DEBUG=1` to enable structured logs across the CLI, supervisor and runtime.

### Changed

- RWH skips the root `steamapps` directory during installation. SteamCMD downloads
  the game and licensed DLC for the selected branch without syncing Workshop subscriptions.
- Session commands now use authenticated file queues in the project instead of named pipes.
- Clarified sandbox permissions and session privacy in `SECURITY.md`.

### Fixed

- `rwh exec` preserves script output on cancellation.
- On Windows, the game no longer holds the caller's output pipe open.
- On Windows, `rwh clean` removes the project's AppContainer registry entry
  if it remains after profile deletion.
- Mod inventories now use consistent paths across platforms.

## [0.2.0] - 2026-12-26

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
  source copies into the stand.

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
- Untrusted inputs are handled more strictly: sandbox file access, runtime IPC
  messages and downloaded release archives are validated and size-limited.
- The installers validate their arguments and accept prerelease tags.
- Development is simpler: `dotnet build` is enough before running the checks;
  E2E fixture dependencies are prepared on demand and runtime packaging lives in
  MSBuild.

### Fixed

- macOS: `init` and `run` find the game inside `RimWorld.app` (content sits at
  the bundle root), the Seatbelt profile covers the game's needs and
  `Player.log` is read from the 1.7 `Logs` folder. Sandboxed game runs remain
  unverified on hardware.
- SteamCMD on Windows: a fresh copy updates itself on its first run; the import
  now repeats the initialization instead of reporting `SOURCE_UNAVAILABLE`. A
  session directory left by an interrupted run is cleaned up on the next import.
- `init` no longer touches `.gitignore` outside a git repository or without
  `git` on PATH, warns about a tracked `.rwh/`, and no longer breaks consent
  checking when `git` is missing.
- The packaged Skill library failed to load on Windows; `INTERNAL_ERROR` now
  prints the full trace.
- Concurrent writes of `run.json` by the supervisor and a `stop` request could
  crash the supervisor; run state is now written atomically.
- A `stop` while the game was still starting force-killed the game after one
  shutdown attempt; the supervisor now retries until the stop deadline.
- An interrupted state write no longer leaves a half-replaced file behind on
  Windows.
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
