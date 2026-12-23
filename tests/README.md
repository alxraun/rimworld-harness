<!-- parents: @.frostline/graph/p-rwh.xml, @.frostline/graph/ss-mod-sources.xml -->
# RimWorldHarness E2E

Public CLI and disk only. Contracts: the Frostline graph. Every scenario cites the node.statement ids it verifies (`--list`, `statements` in results.json). Report deviations with expected and actual values. Never count unexecuted checks as passes.

## Build and run

```bash
# Bash, repository root
dotnet build tests/E2E -m:1 --disable-build-servers
# Roslyn needs a physical entry assembly. Keep the entire publish directory.
dotnet publish tests/Fixture -m:1 --disable-build-servers -p:PublishSingleFile=false -o .work/e2e/pub/fixture

runner=tests/E2E/bin/Debug/net10.0/E2E
rwh="$PWD/dist/rwh-linux-x64"  # published binary
fixture="$PWD/.work/e2e/pub/fixture/RimWorld"
suite=("$runner" "$rwh" "$fixture")
"${suite[@]}" --list           # inventory and assertions
"${suite[@]}"                  # A B
"${suite[@]}" A
"${suite[@]}" run/lifecycle exec/
```

```text
E2E RWH FIXTURE [selection...] [--session DIR] [--keep] [--list]
                [--game-path DIR] [--game-mode headless|nowindow|visible]

A     offline CLI, manifest, init, maintenance, status, exec arguments
B     offline sandboxed fixture: lifecycle, hooks, isolation, history, mods, scripts
C     game/ + github + workshop + steam; run separately from offline tests
all   A B C
```

## Host and fixture

```text
Linux sandbox    bwrap + user namespaces; isolation/refusal needs /usr/bin/setsid
Display          with neither DISPLAY nor WAYLAND_DISPLAY set (Unix) the fixture runs
                 -Headless through its default manifest; a display keeps it rendered.
                 isolation/display-refusal is always rendered and sets both variables
.NET mutexes     writable $XDG_RUNTIME_DIR/.dotnet/shm; redirect XDG_RUNTIME_DIR if needed
Ctrl+C           exit 130 checked on Unix; Windows records notes
Windows VM       SSH is session 0 without a desktop: the sandboxed fixture dies with
                 0xC0000142 there. Run group B through a Scheduled Task with Interactive
                 logon in the user's session (session 1) and wait for its log
Hooks            /bin/sh -c | cmd /d /s /c
Fixture install  publish tree + Data/Core/About/About.xml + Version.txt (1.7.5041)
                 + Assembly-CSharp.dll + user mod excluded by init
Protocol         RWH.Protocol v1; qualify RWHRuntime.RWH.CancellationToken in fixture scripts
Controls         delay=MS early exit=CODE selfexit=MS mismatch ignore unresponsive
                 control=PATH project=PATH previous=PATH
Evidence         args.json (namespace PID), access.json, run.json (wrapper PID)
Recovery         kill owner PID from run.json
exec/timeout     cooperative cancellation, idle slot, fresh token on next call
```

## Real game

```bash
# Licensed RimWorld 1.7, ~1 GB shared copy, Krafs.Rimworld.Ref cached, python on PATH
dotnet build tests/TestMod -m:1 --disable-build-servers  # rwh.test
game=/path/to/RimWorld
"${suite[@]}" game/ --game-path "$game" --game-mode nowindow
"${suite[@]}" game/input game/visual --game-path "$game" --game-mode visible
```

```text
headless    default -Headless, no display/GPU; input and visual check CAPABILITY_UNAVAILABLE
            then skip remaining checks (exit 1)
nowindow    -NoWindow, rendering without window; Linux needs GPU + X socket
visible     desktop window

game/automation     unattended CLI, JSON, exit codes, release
game/runtime        imports, Roslyn, await thread, waits, pause, cancellation, isolation,
                    #r, private access, detached tasks, EXEC_BUSY
game/input          ProbeWindow, mouse, keyboard, release on every exit path
game/visual         resolution, names, collisions, crops, capture after input
game/dpa            live DPA + foreign Harmony patch (07.13–07.18)
                    RWH_E2E_HARMONY defaults to Workshop brrainz.harmony
                    RWH_E2E_DPA defaults to .work/runtime/DPA
game/diagnosis      same-Run Player.log exception despite technical success
game/development    dependency before build, rebuilt mod visible next Run
game/collaboration  live log + concurrent status/exec; human part manual
game/portability    shared manifest and hooks; see generated MANUAL-WINDOWS.md
Game.Audit          list errors in Player.log and rwh.log; fail unexpected markers
                    except known engine noise (Steam API, stubs)
```

## External services

```bash
# Real services, network and applicable authorization required
"${suite[@]}" github
"${suite[@]}" workshop
"${suite[@]}" steam
```

```sh
# GitHub Releases defaults
RWH_E2E_GITHUB_REPO=edbmods/EdBPrepareCarefully
RWH_E2E_GITHUB_TAG=v1.6.2
RWH_E2E_GITHUB_ID=EdB.PrepareCarefully
RWH_E2E_GITHUB_OLD_TAG=v1.6.1
RWH_E2E_GITHUB_AMBIGUOUS=pardeike/Harmony@v2.4.3
# Optional exports: RWH_E2E_GITHUB_ASSET, RWH_E2E_GITHUB_SHA256
```

```text
github      single archive, digest, offline reuse, update report preserving tag
            PACKAGE_ID_MISMATCH, CHECKSUM_MISMATCH, archive lists on
            ASSET_NOT_FOUND and ASSET_AMBIGUOUS
SteamCMD    RWH_E2E_STEAMCMD > RWH_STEAMCMD_PATH > PATH
workshop    require RWH_E2E_WORKSHOP (positive item ID) + RWH_E2E_WORKSHOP_ID (packageId)
steam       invalid tool: DEPENDENCY_MISSING; isolated HOME: STEAM_AUTH_REQUIRED
            imported config: FILE marker, BASE64 (Windows: INVALID_CONFIG), both, missing file
            scan stand and CLI output for generated secret marker
download    RWH_E2E_STEAM=1 plus either an authorized session or a Steam secret
            (RWH_STEAM_CONFIG_FILE; on Unix also RWH_STEAM_CONFIG_BASE64); otherwise
            download skipped
```

## Results

```text
--session DIR     reuse DIR; default .work/e2e/<timestamp>/, fallback system temp
  _shared/        one game init; clone per scenario (CoW or full), clear state/history/AppData
  results.json    session results; each row carries the Frostline statements it verifies
  summary.md      session summary; lists where evidence of non-passing scenarios is kept
  <scenario>/     isolated child, emits E2E-RESULT {json}
    project/      CLI cwd; Run logs and screenshots retained
    output.log    ok/FAIL with expected vs actual
    scenario.json result

--keep            retain everything, including passing scenarios and copied installs
--keep-sessions N keep the N newest sessions (default 5, 0 keeps all); a --session
                  directory is never rotated

Evidence policy   .work/ is disposable: rm -rf .work is always safe. A passing scenario
                  leaves nothing behind; any other outcome keeps its directory minus
                  install/, project/.rwh/game and state/Runtime (~0.1 GB fixture or
                  ~0.9 GB real game per scenario), which the fixture reproduces.

passed    all checks passed, at least one recorded
failed    assertion, crash or zero checks
timeout   child killed at deadline
blocked   SANDBOX_UNAVAILABLE
skipped   SKIP with reason (missing prerequisite or rendering)

exit 0    all passed
exit 1    any failed, timeout or skipped
exit 3    blocked only among non-passes
```
