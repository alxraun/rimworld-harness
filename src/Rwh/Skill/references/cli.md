# CLI · {version}

```text
rwh --help
rwh --version [--json]
rwh <command> [--help] [--json] [-q | --quiet] [-v | --verbose] [--config FILE] ...
rwh init [--game-path DIR | --source steamcmd] [--steamcmd-path FILE] [--steam-username NAME]
rwh run [--profile NAME] [--with ID]... [--without ID]... [--steamcmd-path FILE] [--steam-username NAME] [-- ARG...]
rwh stop
rwh status
rwh exec [--timeout SECONDS] [--file FILE | CODE]
rwh update-mods [--check] [--steamcmd-path FILE] [--steam-username NAME] [ID...]
rwh reset [--yes]
rwh clean [--yes]
```

```text
project         nearest rwh.yaml walking up from cwd
CLI paths       relative to invocation cwd
common flags    before or after command
--config FILE   replace entire manifest, keep project root
--json          one UTF-8 object on stdout, including failures
-q, --quiet     hide the key stages plain mode prints on stderr
-v, --verbose   per-item progress on stderr; never together with --quiet
stages          plain mode only: one stderr line per key stage (init copy, Run
                phases, stop, downloads); exec prints none without -v
--help          offline, global or per command
--version       SemVer of this build, alone with no command; --json adds commit and interface
```

## Run

- Request permission to run `rwh run` outside the agent sandbox in every mode,
  including `-NoWindow` and `-Headless`. Rendered modes also need access to the
  display and GPU drivers (e.g. Vulkan).
- Run `rwh exec`, `rwh status` and `rwh stop` inside the agent sandbox without
  escalation. They communicate with the existing session through workspace files.

```sh
rwh status --json                   # shared session, even with broken YAML
rwh run                             # visible, profile default
rwh run --profile testing -- -NoWindow  # render without a visible window
rwh run -- -Headless                # no rendering
rwh run --with author.localmod --without author.workshopmod
rwh stop                            # exit WITHOUT saving, even with broken YAML
```

```text
--with / --without   one packageId per flag, mod or DLC, current Run only
                     append inactive / remove selected; repeats idempotent
                     conflicting choices fail; preserve project order
mandatory            Core + RWH Runtime; Pickle and DPA are ordinary mods
warnings             no automatic dependency repair
game argv            game.args followed by literal args after --
reserved             -mod, -savedatafolder, -NoFileLog
exclusive            -NoWindow | -Headless
sandbox              trusted code only; outbound network allowed
Linux                system bwrap + user namespaces. Shared X11 clients can interact even under -NoWindow.
experimental          Windows AppContainer / macOS Seatbelt
```

## Status

```jsonc
{
  "run": 42,
  "state": "running",  // idle before first accepted Run
  "busy": true,        // through finalization
  "ready": true,       // reached technical readiness at least once
  "responsive": true,  // current probe, nullable
  "execState": "idle", // idle | running | cancelling | null
  "startedAt": "2026-12-21T05:10:00Z",
  "exitCode": null,    // game process, null if unknown
  "log": ".rwh/runs/0042/logs/Player.log"
  // runError on failure; inspect even when status exits 0
}
```

```text
Run stages (may skip)
  preparing → starting → running → stopping → finalizing → finished | failed

run success              technical readiness only; verify scene, tests and logs separately
nonzero game exit        finished possible after readiness
RUN_TIMEOUT / Ctrl+C     accepted Run continues; check status
MOD_LIST_MISMATCH        game stays available for diagnosis
GAME_EXITED_BEFORE_READY inspect exitCode when available
stop                     cancel preparation or request exit; force after grace period
                         wait for all afterStop commands; repeat safe (alreadyIdle)
pre-launch cancellation  numbered attempt retained, no afterStop
```

```text
.rwh/runs/
  latest/             newest accepted attempt, including failed startup (project root or game cwd)
  0042/               cite numbered paths; stable until rotation
    logs/Player.log   live raw game log; inspect exceptions even on passing tests
    logs/rwh.log      preparation, hooks and runtime
    screenshots/      PNGs
    ...               custom artifacts
```

See [C#](cs-scripting.md) for exec sources, output and cancellation.

## Maintenance

```sh
rwh update-mods --check  # read-only, allowed during Run
rwh update-mods          # optional package IDs; update Workshop, report GitHub (tags pinned)
rwh reset --yes          # delete saves, recreate AppData, reset working Mods
rwh clean --yes          # remove .rwh including history, project skill and sandbox resources
```

```text
idle required    init, run, mutating updates, reset, clean; otherwise STAND_BUSY
reset / clean    missing --yes: warning + CONFIRMATION_REQUIRED, no prompt
update results   inspect each packageId even on exit 1 (partial failure)
status           current | available | updated | skipped | failed
```

## Errors

```text
exit       0 success | 1 operation failed | 2 INVALID_ARGUMENT | 130 INTERRUPTED
error      machine-readable code
message    failure description
details    optional, may include multiple field errors
warnings   nonblocking findings
```

```text
Project
  PROJECT_NOT_FOUND INVALID_CONFIG DEPENDENCY_MISSING GAME_NOT_FOUND
  GAME_VERSION_MISMATCH STEAM_AUTH_REQUIRED SOURCE_UNAVAILABLE
  CONFIRMATION_REQUIRED IO_ERROR
Composition
  PROFILE_NOT_FOUND MOD_NOT_FOUND ASSET_AMBIGUOUS ASSET_NOT_FOUND
  PACKAGE_ID_MISMATCH CHECKSUM_MISMATCH CACHE_INVALID UPDATE_FAILED
Run
  STAND_BUSY SANDBOX_UNAVAILABLE HOOK_FAILED HOOK_TIMEOUT HOOK_OUTCOME_UNKNOWN
  GAME_START_FAILED GAME_EXITED_BEFORE_READY MOD_LIST_MISMATCH RUN_TIMEOUT
  RUN_CANCELLED STOP_FAILED
Runtime
  RUNTIME_UNAVAILABLE VERSION_MISMATCH IPC_ERROR SOURCE_READ_FAILED EXEC_BUSY
  EXEC_TIMEOUT COMPILE_ERROR SCRIPT_ERROR CAPABILITY_UNAVAILABLE DPA_UNAVAILABLE
  DPA_BUSY DPA_INCOMPATIBLE DPA_CLEANUP_FAILED
```
