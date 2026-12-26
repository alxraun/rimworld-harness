# RimWorldHarness

RimWorldHarness (RWH) helps coding agents develop and test RimWorld mods with isolated game sessions, mod dependency management, automated builds, live C# scripting, game state inspection, input simulation, screenshot capture, game log access and performance profiling.

## Requirements

| Platform | Status | Needs |
|---|---|---|
| Linux x86-64 (glibc) | supported | [Bubblewrap](https://github.com/containers/bubblewrap) with user namespaces for `rwh run` |
| Windows x64 | experimental | AppContainer sandbox; the full suite passed headless in a VM, window and input are untested |
| macOS x86-64, arm64 | experimental | Seatbelt; the binary is unsigned; the offline CLI is verified in a VM, sandboxed game runs are unverified |

You need a licensed installation of RimWorld 1.7 or later. The CLI is self-contained. Building your mod may require additional tools.

## Installation

Linux and macOS:

```sh
curl -fsSL https://raw.githubusercontent.com/alxraun/rimworld-harness/main/scripts/install.sh | sh
```

Windows:

```powershell
irm https://raw.githubusercontent.com/alxraun/rimworld-harness/main/scripts/install.ps1 | iex
```

Run `rwh --version` to verify the installation. On Windows, open a new terminal first. On Linux and macOS, make sure `~/.local/bin` is on your `PATH`.

Run the installer again to update. You can also download a binary and checksums from [GitHub Releases](https://github.com/alxraun/rimworld-harness/releases).

## Uninstallation

Linux and macOS:

```sh
curl -fsSL https://raw.githubusercontent.com/alxraun/rimworld-harness/main/scripts/install.sh | sh -s -- --uninstall
```

Windows:

```powershell
irm https://raw.githubusercontent.com/alxraun/rimworld-harness/main/scripts/install.ps1 -OutFile install.ps1
.\install.ps1 -Uninstall
```

Or run the downloaded `install.ps1 -Uninstall` as a file. The uninstaller removes the binary from `~/.local/bin` or `%LOCALAPPDATA%\Programs\Rwh`.

## Quick start

Run this command in your mod’s root directory.

```sh
rwh init
```

Then open the same project in your coding agent and ask it to demonstrate RWH.

> Show me what RimWorldHarness can do with this mod. Launch the game, use C# to check whether the mod loaded, take a screenshot of the main menu and check Player.log for errors. Show me what you found and leave the game open.

## How it works

`rwh init` looks for your local RimWorld installation, prepares a private game copy under `.rwh/` and installs the [RWH skill](src/Rwh/Skill/SKILL.md) in `.agents/skills/rwh/`. On first setup, it creates `rwh.yaml` for dependencies, load order, launch profiles and build hooks.

The agent can run C# against the live game, simulate input and capture screenshots. You can play in the same session while the agent inspects game state and logs. Each project has its own saves, and each run keeps its own `Player.log`.

The game runs in a sandbox. Build hooks run on your host, and the CLI reads C# `#load` files with your permissions. Use trusted project configurations and scripts.

## License

[MIT](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md)

RimWorld is a trademark of Ludeon Studios. This project is independent of Ludeon Studios.
