<!-- parents: @.frostline/graph/s-testing.xml -->
# RimWorldHarness E2E tests

Public CLI and disk only. Contracts: the Frostline graph; each scenario cites the statements it verifies by FQID in the header above its method (`--list` prints them, `results.json` carries them). Report deviations with expected and actual values. Never count unexecuted checks as passes.

## Build and run

```bash
# Bash, repository root
dotnet build tests/Rwh.E2ETests -m:1 --disable-build-servers
dotnet publish tests/Rwh.FakeGame -m:1 --disable-build-servers -p:PublishSingleFile=false -o .work/tests/pub/standin

checks=(tests/Rwh.E2ETests/bin/Debug/net10.0/Rwh.E2ETests "$PWD/src/Rwh/bin/Debug/net10.0/rwh" "$PWD/.work/tests/pub/standin/RimWorld")
"${checks[@]}" --list             # inventory, requirements and verified statements
"${checks[@]}"                    # cli sandbox: every scenario without the game
"${checks[@]}" run/ isolation/    # by prefix
"${checks[@]}" game --game-path /path/to/RimWorld
"${checks[@]}" --jobs 1          # one scenario at a time
```

```text
Rwh.E2ETests RWH STAND-IN [selection...] [--game-path DIR] [--session DIR] [--keep] [--keep-sessions N] [--jobs N] [--list]

selection   scenario name, name prefix (run/), a requirement or all
            cli      the rwh binary only
            sandbox  the product sandbox and the stand-in process (includes cli); default: cli sandbox
            game     a licensed RimWorld 1.7 through --game-path, always -Headless (includes sandbox)
             network  GitHub Releases and SteamCMD with their authorization
             serial   every scenario with a `serial:` header
             A requirement selects every scenario whose most demanding requirement it is.
             A scenario whose requirement the machine cannot meet is blocked, never skipped.
--jobs N     up to N scenarios at once (default: processor count / 4, at most 4)
             at most ceil(N / 2) real games run together
```

A scenario is one hypothesis: one stand, a set of checks, the statements it verifies. A failed check stops the scenario; `Cli.Multiple` records a block of independent checks before stopping. One suite, one verdict: `passed` needs at least one executed check; `failed`, `timeout`, `skipped` and `blocked` inside the selection are failures. Exit 0 all passed, 1 any failure or skip, 3 only blocked, 2 usage or inventory error.

Use `quick` for help, initialization, Run lifecycle and exec argument checks.
Use `affected --list` to preview local scenarios matching the Frostline parents of changed C# product files since HEAD, including untracked files.
This heuristic falls back to the local suite for unknown changes or missing coverage.
It excludes network checks and includes game scenarios only with `--game-path`.
Run the full suite before release.
Scenario files under `Scenarios/` use a public static class matching their filename.
`Infrastructure/` contains discovery, scheduling, CLI helpers and fixtures.

## Concurrency

Every scenario is a child process with its own output directory and environment, so with `--jobs` above 1 they share the machine; a scenario's output is printed when it ends and `results.json` keeps the inventory order. The header decides how a scenario may run:

```text
// timeout: 300            seconds, 1 to 3600 (default 180)
// serial: <reason>        optional; the scenario runs alone after the others
```

Mark a scenario `serial` when it asserts a wall-clock window, signals a process by pid or kills a process. Poll state on disk (`run.json`) and take one `status` call for the authoritative answer; do not sleep for a fixed time when a condition can be awaited.

When selected together, `lib/pawns`, `lib/snapshot` and `lib/things` share one game.
Each creates a new map. Between scenarios the fixture unloads the map, verifies the
main menu and checks responsiveness before reuse. A failure ends reuse. The failed
scenario's `fixture.txt` identifies the project containing its numbered logs.
Selecting just one of these scenarios creates a dedicated game.

## Stands

```text
cli      the rwh binary; the stand-in installation is copied in for init
sandbox  rwh runs the stand-in process inside the product sandbox (bwrap + user namespaces
         on Linux; isolation/refusal needs /usr/bin/setsid). It speaks the protocol, records
         arguments, environment and access and obeys delay= early exit= selfexit= mismatch
         ignore unresponsive control= project= previous=. It never runs scripts.
game     rwh init copies the real installation into a fresh project per fixture; the game
         starts -Headless. Rendering, input and screenshots are verified manually, outside tests.
network  real GitHub Releases, Workshop and SteamCMD
```

Tests know nothing about the host: no VM, SSH, display server or session setup. If `.NET` reports a read-only runtime directory, redirect `XDG_RUNTIME_DIR` to a writable one.

## Real game

```bash
# Licensed RimWorld 1.7, python on PATH, Krafs.Rimworld.Ref cached
dotnet build tests/Rwh.TestMod -m:1 --disable-build-servers  # rwh.test
"${checks[@]}" game --game-path "$game"
```

```text
game/automation     unattended CLI, JSON, exit codes, release
game/runtime        imports, Roslyn, await thread, waits, pause, cancellation, isolation,
                    #r, private access, detached tasks, EXEC_BUSY
game/dpa            live DPA + foreign Harmony patch; RWH_CHECKS_HARMONY defaults to the Workshop
                    brrainz.harmony, RWH_CHECKS_DPA to .work/runtime/DPA
game/diagnosis      same-Run Player.log exception despite technical success
game/development    dependency before build, rebuilt mod visible next Run
game/collaboration  live log + concurrent status/exec; human part manual
game/isolation      sandbox denials through exec
game/portability    shared manifest and hooks; the Windows half is manual (MANUAL-WINDOWS.md)
game/recovery       supervisor SIGKILL with a live game
exec/*               script streams, errors, timeout, #load, Ctrl+C
lib/time             Step exact, Play until/maxTicks/forced pause, Run pauses on dispose
lib/game             Start Flat/Natural, determinism, Save/Load/Saves/ExitToMenu, Flat save reload
lib/pawns            Spawn/Get/Info/Heal/SetWork, NextJob query, SetJob/ClearJob against vanilla job
lib/things           Spawn overloads and rejections, Find/Get across exec and through a carry slot
lib/snapshot         every ChangeKind against vanilla state, IsPawn, empty Diff
lib/load             #load from project root, --file in a subdirectory, duplicate load, diagnostic lines
lib/input            Click/Drag/Hover/Shot propagate CAPABILITY_UNAVAILABLE headless; Jump
```

## External services

```bash
"${checks[@]}" network
```

```sh
# GitHub Releases defaults
RWH_CHECKS_GITHUB_REPO=edbmods/EdBPrepareCarefully
RWH_CHECKS_GITHUB_TAG=v1.6.2
RWH_CHECKS_GITHUB_ID=EdB.PrepareCarefully
RWH_CHECKS_GITHUB_OLD_TAG=v1.6.1
RWH_CHECKS_GITHUB_AMBIGUOUS=pardeike/Harmony@v2.4.3
# Optional exports: RWH_CHECKS_GITHUB_ASSET, RWH_CHECKS_GITHUB_SHA256
```

```text
github      single archive, digest, offline reuse, update report preserving tag,
            PACKAGE_ID_MISMATCH, CHECKSUM_MISMATCH, archive lists on ASSET_NOT_FOUND and ASSET_AMBIGUOUS
SteamCMD    RWH_CHECKS_STEAMCMD > RWH_STEAMCMD_PATH > PATH; the game download also needs
            RWH_CHECKS_STEAM=1 and RWH_CHECKS_STEAM_USERNAME=<account name> (a saved SteamCMD
            session) or an imported config.vdf
workshop    require RWH_CHECKS_WORKSHOP (positive item ID) + RWH_CHECKS_WORKSHOP_ID (packageId)
steam       isolated HOME: STEAM_AUTH_REQUIRED without a name and for a name without a session;
             imported config; download only with RWH_CHECKS_STEAM=1 plus a name or a secret
```

SteamCMD without the network runs in the default selection as `steamcmd/*`: a POSIX stand-in
records every call (account names masked to their length) and answers per scenario — anonymous
Workshop download and reuse, `--steam-username` over `RWH_STEAM_USERNAME`, refusal reasons,
exit 7 after a success line, tool lookup priority, and that a Steam configuration in the home
directory is never read.

## Results

```text
--session DIR     reuse DIR; default .work/tests/<timestamp>/, fallback system temp
  results.json    UTC start, elapsed durationMs, jobs, results and verified statements
                  commandMs totals foreground CLI time by command within a scenario
  summary.md      session summary; lists where evidence of non-passing scenarios is kept
  <scenario>/     isolated child, emits E2E-Result {json}
    project/      CLI cwd; Run logs and screenshots retained
    output.log    ok/FAIL with expected vs actual
    scenario.json result

--keep            retain everything, including passing scenarios and copied installs
--keep-sessions N keep the N newest sessions (default 5, 0 keeps all); a --session
                  directory is never rotated

Evidence policy   .work/ is disposable. A passing scenario leaves nothing behind; any other
                  outcome keeps its directory minus install/, project/.rwh/game and
                  state/Runtime, which the stand reproduces.
```

## Selecting by change

| Change | Scenarios |
|---|---|
| CLI parsing, help | `help/root`, `cli/`, `init/new-project` |
| Run lifecycle, supervisor | `run/`, `game/recovery` |
| Sandboxes | `isolation/`, `game/isolation` |
| Runtime, scripting, protocol | `exec/`, `game/runtime` |
| Mod sources | `mods/order`, then `network` |
| DPA | `game/dpa` |

Coverage by grep: `grep -rn "verifies:.*m-recovery" tests/Rwh.E2ETests` lists the scenarios citing a statement; `checks --list` shows every cited statement, and a statement no scenario cites is unverified.
