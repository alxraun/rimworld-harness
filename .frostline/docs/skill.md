# RWH Skill authoring

## Audience

- Write for an autonomous coding agent using the installed Skill.
- Assume fluency in shell, YAML and C#. Include only RWH-specific facts.
- Give the agent tools, constraints and observable outcomes. Leave investigation and test strategy to the agent.
- Specify order only for required dependencies.

## Format

- No prose paragraphs, introductions, walkthroughs or recaps.
- Prefer diagrams, syntax blocks, signatures and compact tables.
- Use short bullets for facts that do not fit a diagram.
- Put critical details inline, beside the affected command, field or call.
- Omit comments that repeat names, arguments or return types.

```sh
rwh run -- -NoWindow     # rendering available
rwh run -- -Headless     # no rendering
rwh stop                 # exits WITHOUT saving
```

```text
#load path resolution
  argument / stdin  → invocation directory
  inside a file     → containing directory
  absolute path     → as given
  ⚠ trusted sources only — host reads can escape the project
```

## Navigation

- Keep SKILL.md small. Route each task directly to its reference or section.
- Describe capabilities in front matter so the agent can select the Skill.
- Give each fact one home. Link to it from other topics.

```text
SKILL.md                          task index + essential startup constraints
├── references/configuration.md  game, mods, profiles, hooks, limits
├── references/cli.md            commands, Run state, logs, errors
├── references/cs-scripting.md   all C# examples, Screen, Input, Lib, DPA
└── lib/*.csx                    loadable helpers
```

```markdown
| Task | Reference |
|---|---|
| Read Run state and logs | [Status](references/cli.md#status) |
| Capture PNGs | [Screen](references/cs-scripting.md#screen) |
```

## Examples and API contracts

- Use minimal, executable examples with explicit dependencies.
- Preserve exact defaults, units, path bases, state changes, limits and failure conditions.
- Show shared constraints once per group. Annotate exceptions at the point of use.

```csharp
#load ".agents/skills/rwh/lib/RwhGame.csx"
#load ".agents/skills/rwh/lib/RwhTime.csx"

var map = await RwhGame.Start();  // Flat map, paused
await RwhTime.Step(60);
```

```text
RwhInput, RwhScreen  → IntVec3 map cells
Rwh.Mouse            → screen pixels
RwhTime.Step(ticks)  → one tick per frame, paused on return
```

## Distribution

- Keep references self-contained and usable offline from the installed project.
- Omit Frostline parents, repository internals and implementation history.
- Use {version} for the build version.
- Keep topic help identical to the installed reference after version substitution.

```text
rwh --help cli            = references/cli.md
rwh --help configuration  = references/configuration.md
rwh --help cs-scripting   = references/cs-scripting.md
```
