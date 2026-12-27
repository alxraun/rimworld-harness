---
name: rwh-coding
description: RWH coding rules — debug logging discipline and conventions. Load before writing or modifying code under src/.
---

# RWH Coding

## Logging

Only through `Rwh.Protocol.Log`; never `Console.WriteLine` / `Verse.Log` for diagnostics.

Grep-stable format:

```
[Class:Method][LEVEL] event VARIABLES: {k=v}
```

- dot-notated event, no prose
- `VARIABLES: {}` when empty

Levels:

- `Debug` — hot paths, transport frames, internal loop state
- `Info` — milestones, lifecycle changes, contract dispatches
- `Warning` — recoverable anomalies, degraded operation
- `Error` — invariant violations, contract breaches, swallowed asynchronous failures

## Gate

- Emission is off unless the `RWH_DEBUG` environment variable is `1` or `true`.
- A process without a bound `Log.Sink` discards lines; entry points bind their own log file (the game runtime binds it to `rwh.log`). Never write diagnostics to command stderr.
- Under `RWH_DEBUG` a missing line means the event did not happen — no throttling, sampling or deduplication.
- Swallowed asynchronous work (fire-and-forget tasks) must surface as `Log.Error`, never fail silently.
