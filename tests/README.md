<!-- parents: @.frostline/graph/s-testing.xml -->
# End-to-end tests

Run from the repository root. The runner builds RWH and prepares the fixtures required by the selected scenarios.

```sh
dotnet run --project tests/Rwh.E2ETests -- quick
dotnet run --project tests/Rwh.E2ETests
dotnet run --project tests/Rwh.E2ETests -- affected --list
dotnet run --project tests/Rwh.E2ETests -- game --game-path /path/to/RimWorld
```

## Choose scenarios

| Selection | Scope |
|---|---|
| `quick` | Help, initialization, Run lifecycle and exec arguments |
| No arguments | Offline suite, including FakeGame in the product sandbox |
| `affected` | Match uncommitted C# changes to Frostline contracts. Fall back to all available local scenarios when the mapping is incomplete. |
| `run/` or `run/stop-phases` | A group or one scenario |
| `cli`, `sandbox`, `game`, `network` | Scenarios grouped by their most demanding requirement |

Combine selectors to run their union. Append `--list` to preview the selection without preparing fixtures. Use `--help` for all options. To test a published host, pass `--rwh FILE`.

## Environments

- **Sandbox** uses the same isolation as `rwh run`. Linux needs Bubblewrap and user namespaces.
- **Game** requires licensed RimWorld 1.7 via `--game-path` or `RWH_GAME_PATH`. The runner builds TestMod and launches with `-Headless`. For `game/dpa`, set `RWH_CHECKS_HARMONY` and `RWH_CHECKS_DPA` if the local copies are outside the [default locations](Rwh.E2ETests/Infrastructure/GameFixture.cs). Verify rendering, physical input and screenshots manually.
- **Network** contacts GitHub Releases and Steam. Workshop needs `RWH_CHECKS_WORKSHOP` (item ID) and `RWH_CHECKS_WORKSHOP_ID` (package ID). Steam game downloads require explicit opt-in with `RWH_CHECKS_STEAM=1` and authentication. See [external service settings](Rwh.E2ETests/Scenarios/External.cs).

## Inspect a run

Each session writes `summary.md` and `results.json` under `.work/tests/`. The JSON includes elapsed time and per-command timings. Failed scenarios retain `output.log` and `project/.rwh/runs/NNNN/logs/`. For shared games, follow `fixture.txt` to the owning scenario.

Use `--keep` to retain passing runs and copied installations, `--session DIR` to choose a directory outside automatic rotation, or `--jobs 1` to run sequentially.

Exit codes are `0` for all passed, `1` for failures or skips, `2` for invalid arguments, inventory or setup errors, and `3` when only blocked scenarios remain.

## Add a scenario

Add a public static `Task` method to the matching class in [Scenarios](Rwh.E2ETests/Scenarios). Follow a nearby header for `scenario`, `summary`, `requires` and `verifies`. The runner validates every cited Frostline statement. Use `serial` for exclusive timing or process control.

Exercise the CLI and observable files. Keep each scenario independently runnable. Only share a game when cleanup can be verified between scenarios.
