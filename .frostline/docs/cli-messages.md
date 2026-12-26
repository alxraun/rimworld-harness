# CLI message style · concept examples

Reference for the approved look of `rwh` output. Text is illustrative, not a snapshot of
the current build: names, durations, run numbers and paths change. The style rules are
the contract.

## Rules

- stdout carries the result only: the verdict line plus indented fields; `--json` replaces
  it with one flat object on stdout.
- Everything the user sees while a command runs goes to stderr and never mixes with the
  result: key stages (`•`), warnings (`!`), errors (`✗`), and with `-v` per-item detail.
- A stage line appears only after a short delay, so fast commands stay silent. On a
  terminal the line is rewritten in place with its duration; redirected, it stays open.
- Colors only on a terminal: green verdicts, red errors, yellow warnings, dim stages;
  off without `NO_COLOR` unset, `TERM=dumb` or redirection.
- Errors end with a stable `[CODE]`; the code is for scripts, the sentence is for humans.
  Warnings and hints are indented under the line they explain.
- `--quiet` shows the result only. `-v` shows stages as closed lines plus detail per item.
  `exec` is silent without `-v`: its stderr belongs to the script. `-q` and `-v` together
  are INVALID_ARGUMENT.
- Exit codes: 0 success, 1 operational failure, 2 INVALID_ARGUMENT, 130 INTERRUPTED.

## init

```console
$ rwh init --game-path /games/RimWorld
• Copying game from /games/RimWorld…            (12.4 s)
• Preparing dependencies…                       (0.3 s)
• Installing Skill…                             (0.1 s)
✓ Project initialized
  RimWorld       1.7.4104 (local)
  Game           .rwh/game/RimWorld/
  Mods           .rwh/game/RimWorld/Mods/
  Dependencies   .rwh/mods/
  Skill          .agents/skills/rwh/SKILL.md
  Changed        rwh.yaml, game, skill

$ rwh init
✓ Project is up to date

$ rwh init -v                   # stages close with ✓ plus per-item detail
init in /home/alx/mod
• Copying game from /games/RimWorld…
  .rwh/game/Incoming/Assembly-CSharp.dll
  …
  ✓ Copying game from /games/RimWorld (12.4 s)
• Preparing dependencies…
  brrainz.harmony  reuse 2.4.3 (cached)
  ✓ Preparing dependencies (0.3 s)
✓ Project is up to date

$ rwh init --game-path /games/RimWorld -q
✓ Project initialized
  …same fields…
```

## run

```console
$ rwh run
• Run #1 preparing mods and hooks…
• Run #1 starting game…                         (0.4 s)
• Run #1 waiting for readiness…                 (15.7 s)
✓ Run #1 ready
  Profile        default
  Player log     .rwh/runs/0001/logs/Player.log

$ rwh run
• Run #2 preparing mods and hooks…
✗ beforeRun[0] exited with code 1 [HOOK_FAILED]
✗ Run #2 · Failed
  Started        2026-12-25T21:32:10Z
  Reached ready  No
  Harness log    .rwh/runs/0002/logs/rwh.log

$ rwh run --json                # stderr stays empty without -v
{"run":1,"state":"running","ready":true,"log":".rwh/runs/0001/logs/Player.log"}

# startup outlives the client wait; the Run keeps going in the background
! Startup timed out [RUN_TIMEOUT]
  Startup continues in the background. Check rwh status.
• Run #3 waiting for readiness…                 (10.0 s)

# loaded composition differs; the game stays up for diagnosis
✗ Loaded mods differ from expected order. Session remains available. [MOD_LIST_MISMATCH]
  The game remains available for inspection.
● Run #5 · Running
  Reached ready  No
Expected mods:
  lumeon.core
  rwh.runtime
Loaded mods:
  rwh.runtime
  lumeon.core
```

## status

```console
$ rwh status
● Run #1 · Running
  Started        2026-12-25T21:30:00Z
  Game           Responsive
  Reached ready  Yes
  Script         idle
  Player log     .rwh/runs/0001/logs/Player.log

$ rwh status
○ No runs yet

$ rwh status
○ Run #1 · Finished
  Started        2026-12-25T21:30:00Z
  Reached ready  Yes
  Game exit      0
  Player log     .rwh/runs/0001/logs/Player.log
```

## stop

```console
$ rwh stop
• Run #1 stopping…
✓ Run #1 stopped                                (2.1 s)
  Reason         stopped
  Player log     .rwh/runs/0001/logs/Player.log

$ rwh stop                      # the game ignores shutdown; forced after the stop limit
• Run #2 stopping…
! Run #2 did not exit in 30 s, forcing…         (30.0 s)
! Run #2 stopped by force
  Reason         stopped

$ rwh stop                      # a finished Run still reports its fault; exit stays 0
○ No active session
! Run #2: Game exited before confirming readiness [GAME_EXITED_BEFORE_READY]

$ rwh stop                      # nothing to stop at all
○ No active session
```

## exec

```console
$ rwh exec 'Console.WriteLine(Current.ProgramState);'
Playing

$ rwh exec --file scenario.csx -v
• compiling…                                    (1.8 s)
  accepted, remainingMs 60000
Playing

$ rwh exec --timeout 5 'while(true){Console.WriteLine(".");}'
.........<already printed>
✗ Execution timed out. Cancellation requested. [EXEC_TIMEOUT]
  Check rwh status.

$ rwh exec                      # no source given
✗ Supply CODE, --file or redirected stdin. [INVALID_ARGUMENT]
  See rwh --help.
```

## update-mods

```console
$ rwh update-mods --check
brrainz.harmony          current  2.4.3
edb.preparecarefully     available  1.6.1 → 1.6.2

$ rwh update-mods
• downloading edb.preparecarefully…             (4.2 s)
brrainz.harmony          current  2.4.3
edb.preparecarefully     updated  1.6.2

$ rwh update-mods pardeike.harmony
✗ pardeike.harmony: Choose an explicit asset for pardeike/Harmony@v2.4.3. Archives: … [ASSET_AMBIGUOUS]
✗ One or more updates failed. [UPDATE_FAILED]
```

## reset / clean

```console
$ rwh reset
✗ reset deletes saved games. Pass --yes to confirm. [CONFIRMATION_REQUIRED]
Deletion targets:
  .rwh/game/AppData/
  .rwh/game/RimWorld/Mods/

$ rwh reset --yes
Reset:
  .rwh/game/AppData/
  .rwh/game/RimWorld/Mods/
! reset deletes saved games.

$ rwh clean --yes
Removed:
  .rwh/
  .agents/skills/rwh/
! clean deletes saved games.
```

## Syntax errors

```console
$ rwh bogus
✗ Unknown command bogus [INVALID_ARGUMENT]
  See rwh --help.

$ rwh -q -v init
✗ --quiet and --verbose are mutually exclusive [INVALID_ARGUMENT]
  See rwh --help.

$ rwh status                    # before any project exists
✗ No rwh.yaml found. Run rwh init. [PROJECT_NOT_FOUND]
```
