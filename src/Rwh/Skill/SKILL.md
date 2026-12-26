---
name: rwh
description: Use RimWorldHarness (rwh) to test RimWorld mods in isolation, manage mod dependencies, run live C# scripts, simulate input, capture screenshots, inspect game logs, profile performance.
---

# RimWorldHarness {version}

A new `rwh.yaml` starts with an empty profile. [Configure the project mod](references/configuration.md#rwh.yaml) before testing it.

```sh
rwh status --json  # active or last Run, shared across profiles, agents and humans
```

| Task | Reference |
|---|---|
| Install game, configure mods, profiles, build hooks, limits | [Configuration](references/configuration.md) |
| Launch, inspect, stop, update or clean | [CLI](references/cli.md) |
| Read Run state, logs and errors | [Status](references/cli.md#status) · [Errors](references/cli.md#errors) |
| Execute C#, wait for frames or ticks, cancel | [C#](references/cs-scripting.md) |
| Capture PNGs, click, drag, type | [Screen](references/cs-scripting.md#screen) · [Input](references/cs-scripting.md#input) |
| Start a game, step time, spawn, diff the map | [Lib](references/cs-scripting.md#lib) |
| Measure methods or types | [DPA](references/cs-scripting.md#dpa) |
