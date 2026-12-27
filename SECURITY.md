# Security policy

Only the 0.1.x release line receives security fixes.

## Reporting a vulnerability

[Report a vulnerability privately on GitHub](https://github.com/alxraun/rimworld-harness/security/advisories/new). If the form is unavailable, open a public issue asking only for a private contact channel.

Report sandbox failures, unauthorized session control, credential leaks, writes outside intended directories and download integrity failures. Include `rwh --version`, your OS, reproduction steps, expected and observed behavior, and impact. Redact secrets from logs and screenshots. Never share the entire `.rwh/` directory.

## Security boundaries

Use only trusted projects, mods and scripts. The game sandbox limits accidental access. Do not rely on it to contain malicious code.

### On the host

Your coding agent, the CLI and build tools operate outside the game sandbox.

- Review the nearest `rwh.yaml` in the current directory or its parents, or the file selected by `--config`. Hooks run automatically with your permissions. Their output goes into `rwh.log`, which the game can read.
- `rwh exec` reads `--file` and nested `#load` sources with your permissions, even outside the project, and sends them to the game.
- RWH ignores `.gitignore` when copying local mods. With `path: .`, use [`include`](src/Rwh/Skill/references/configuration.md#local-mods) to select game files explicitly. Otherwise private files such as `.env` can reach the game.

RWH limits each queue to 64 MiB and 512 files. These limits govern RWH writes.
Other programs with directory access can consume space independently. While the
server runs it periodically removes abandoned messages. After a crash, remaining
messages may stay on disk until the next Run or `rwh clean --yes`.

### In the game

RWH requires an OS sandbox to launch RimWorld. Mods, scripts and child processes share the game's permissions.

- **Session control.** Treat write access to the project as control of the stand. The private `.rwh/state/` directory holds channel keys and temporary messages, including script sources and output. RWH authenticates messages and stores their contents in plaintext. The game can access its own queue under `.rwh/state/ipc/`. Keep this directory out of backups shared with others.
- **Writable files.** The game can modify `.rwh/game/` and the current run's artifacts, including logs. Changes to the game copy, working mods and saves can persist across runs and profiles.
- **Protected files.** The game should have no direct access to original project files, cached dependencies, other runs, unrelated user files or `.rwh/state/`, which holds session keys.
- **Network.** Outbound connections are allowed.
- **Linux desktop.** Clients sharing an [X11 or XWayland display](https://wayland.freedesktop.org/docs/book/Xwayland.html) can interact even with `-NoWindow`. Use `rwh run -- -Headless` to avoid sharing display and audio sockets, display credentials and GPU devices.

### Downloads and credentials

- Installers verify the binary against a checksum from the same release. Anyone able to replace both can pass that check. Installers use `GITHUB_TOKEN` or `GH_TOKEN` when set.
- RWH prepares all remote mods, including those outside the active profile. For GitHub mods, set `sha256` to verify downloads against a digest you trust.
- Keep SteamCMD session files outside the project. RWH removes SteamCMD import variables from hook and game environments. Hooks can still read any file you can.
