# Security policy

Only 0.2.x releases receive security fixes.

## Reporting a vulnerability

[Report vulnerabilities privately on GitHub](https://github.com/alxraun/rimworld-harness/security/advisories/new). If the form is unavailable, open a public issue asking only for a private contact channel.

Include `rwh --version` output, your OS, reproduction steps, expected and observed behavior, and impact. Redact secrets from logs and screenshots. Never share the entire `.rwh/` directory.

## Security boundaries

Use only trusted projects, mods and scripts. The game sandbox limits accidental access. Do not rely on it to contain malicious code.

### On the host

Your coding agent, the CLI and build tools run outside the sandbox.

- **Hooks.** Project hooks run automatically with your permissions. The game can read their output.
- **Scripts.** RWH sends script sources to the game, including files loaded from outside the project.
- **Local mods.** RWH ignores `.gitignore` when copying mods, so private files can reach the game.

### In the game

Mods, scripts and child processes share the game's sandbox permissions.

- **Files.** The game can modify `.rwh/game/` and current run artifacts, including logs. Changes to mods and saves can persist across runs and profiles. The sandbox should prevent direct access to original project files, cached dependencies, other runs and unrelated user files.
- **Network.** Outbound connections are allowed.
- **Linux desktop.** Clients sharing an [X11 or XWayland display](https://wayland.freedesktop.org/docs/book/Xwayland.html) can interact even when the game window is hidden.

### Session control

Assume anyone with project write access can control the session. RWH authenticates messages but stores their contents, including script sources and output, in plaintext. Keep `.rwh/state/` private.

### Downloads

Verify downloads against a trusted checksum. A checksum distributed with a binary cannot protect against an attacker who can replace both.
