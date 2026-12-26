# RimWorldHarness

RimWorldHarness (RWH) is a CLI that lets coding agents develop and test RimWorld mods autonomously.

An agent can manage mod dependencies and load order, launch RimWorld in an OS-level sandbox and verify changes in the running game. It can execute live C#, simulate input, capture screenshots, inspect logs and profile mod performance with Dubs Performance Analyzer.

## Installation

Check the [requirements](#requirements) for your platform before installing.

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

<details>
<summary>Uninstallation</summary>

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

</details>

## Quick start

Run this command in your project’s root directory.

```sh
rwh init
```

Open the same project in your coding agent and give it this prompt.

> Explore this mod and pick one feature worth showing off. Use RimWorldHarness to set up a short demo in a visible game window and show me the feature in action. Use C# to verify what happened, capture a screenshot and tell me what to look for. Leave the game open on the scene so I can try it myself.

## What you can do with RWH

### Autonomous mod development

- Give your agent a bug report and a save to reproduce the problem.
- Let it inspect live game state and trace errors in `Player.log` while you play.
- Ask it to fix the mod, replay the scenario and show you before-and-after screenshots.

### Mod compatibility

- Combine local mods with dependencies from Steam Workshop and GitHub Releases.
- Define launch profiles for different mod lists and load orders.
- Isolate a conflict with `--with` and `--without` for a single run.

### Automated testing

- Write end-to-end scenarios in C# scripts (`.csx`) that run inside RimWorld.
- Use Python or pytest to call `rwh exec --json --file scenario.csx` and check the results.
- Replay the same tests with different mod lists, load orders and saves.

### Custom developer tools

- Build an HTML and JavaScript panel with a local Python or Node.js backend that calls `rwh exec`.
- Tune weapon stats with sliders and try the changes in combat.
- Inspect a pawn’s current job and queue without adding debug UI to your mod.

### Steam Workshop screenshots and videos

- Script a scene by placing buildings, props and pawns on a map.
- Set the weather, time of day and camera position, then capture screenshots.
- Replay a scripted sequence for multiple takes with an external video recorder.

### Performance profiling

- Measure specific methods over game ticks or rendered frames with DPA.
- Repeat the same workload with progressively larger colonies.
- Compare timings across commits to spot regressions.

## How it works

`rwh init` finds your RimWorld installation, prepares a private copy under `.rwh/` and installs the [RWH skill](src/Rwh/Skill/SKILL.md) in `.agents/skills/rwh/`. On first setup, it creates [`rwh.yaml`](src/Rwh/Skill/references/configuration.md) for mod dependencies, load order, launch profiles and build hooks.

Each project has its own saves. The [CLI](src/Rwh/Skill/references/cli.md) supports `--json` so agents and scripts can track each run and read its results.

| Command | What it does |
|---|---|
| `rwh run` | Launches RimWorld with the selected mod profile. |
| `rwh status` | Reports session state, readiness and log location. |
| [`rwh exec`](src/Rwh/Skill/references/cs-scripting.md) | Runs C# inside the live game. |
| `rwh stop` | Stops the game without saving. |
| `rwh reset --yes` | Deletes saves and resets game settings and working mod copies. |
| `rwh clean --yes` | Removes `.rwh/` (including saves and run history), the project skill and sandbox resources. |

Each run keeps its logs and screenshots in a numbered directory under `.rwh/runs/`. Optional hooks let you invoke your own build tools before launch or run commands after the game exits.

The game runs in a sandbox. Build hooks run on your host, and the CLI reads C# `#load` files with your permissions. Use trusted projects, mods and scripts. See [security boundaries](SECURITY.md#security-boundaries) for details about shared displays and persistent game files.

## Requirements

| Platform | Status | Needs |
|---|---|---|
| Linux x86-64 (glibc) | supported | [Bubblewrap](https://github.com/containers/bubblewrap) with user namespaces for `rwh run` |
| Windows x64 | experimental | AppContainer sandbox; the full suite passed headless in a VM, window and input are untested |
| macOS x86-64, arm64 | experimental | Seatbelt; the binary is unsigned; the offline CLI is verified in a VM, sandboxed game runs are unverified |

You need a licensed installation of RimWorld 1.7 or later. The CLI is self-contained. Building your mod may require additional tools.

## License

[MIT](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md)

RimWorld is a trademark of Ludeon Studios. This project is independent of Ludeon Studios.
