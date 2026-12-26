# Security policy

## Supported versions

Only the 0.1.x release line receives security fixes.

## Reporting a vulnerability

Use **Security → Report a vulnerability** on GitHub. If unavailable, open a public issue asking only for a private contact channel. Keep vulnerability details private.

Include `rwh --version`, your operating system, steps to reproduce, and expected and observed behavior. Redact credentials and tokens.

## Security boundaries

**Host.** Review `rwh.yaml` and scripts before use. Hooks run as your user outside the sandbox. The CLI reads `--file` and `#load` sources with your permissions, including paths outside the project, then sends them to the game.

**Game.** RimWorld, mods and C# submitted through `rwh exec` run in the same sandbox. They can modify `.rwh/game/` and current run artifacts and access the internet. The sandbox limits accidental access. Use only trusted code.

Changes inside the game copy can persist across runs. Use `rwh init` to refresh the game installation. Reinitialization preserves working mods and saves.

**Linux displays.** A shared X11 or XWayland server allows interaction between its X11 clients. This also applies to hidden windows (`-NoWindow`). When rendering is unnecessary, use `rwh run -- -Headless` to omit display sockets, X credentials, GPU devices and audio sockets.

**Distribution.** Installers verify downloads against SHA-256 checksums from the same release. This check cannot establish the release’s authenticity.

**Examples of reportable issues**

- Launches without sandbox protection or game access to unrelated user files, project sources or other runs.
- Exposure of SteamCMD credentials, tokens or other secrets.
- Writes outside intended directories during setup, mod updates, archive extraction or cleanup.
- Release or installer integrity failures, including checksum mismatches accepted by an installer or a failed download replacing a working binary.
