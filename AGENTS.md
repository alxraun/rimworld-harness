# RimWorldHarness

RimWorldHarness lets coding agents develop, test and profile RimWorld mods in isolated game sessions.

## Build and test

Use the SDK pinned in [global.json](global.json). Rebuild the host after runtime changes. It embeds the runtime bundle.

```bash
# Linux, Bash, repository root
dotnet build src/Rwh -m:1 --disable-build-servers
dotnet build tests/Rwh.E2ETests -m:1 --disable-build-servers
dotnet publish tests/Rwh.FakeGame -m:1 --disable-build-servers -p:PublishSingleFile=false -o .work/tests/pub/standin

checks=(tests/Rwh.E2ETests/bin/Debug/net10.0/Rwh.E2ETests "$PWD/src/Rwh/bin/Debug/net10.0/rwh" "$PWD/.work/tests/pub/standin/RimWorld")
"${checks[@]}" --list
"${checks[@]}" quick           # smoke tests
"${checks[@]}"                 # cli sandbox: everything that needs no game
"${checks[@]}" run/            # by prefix
"${checks[@]}" game --game-path /path/to/RimWorld   # real game, -Headless
```

Select [affected scenarios](tests/README.md). Each scenario is a method with a header citing the Frostline statements it verifies; `requires` says what the machine must provide (`cli`, `sandbox`, `game`, `network`). Rendering, input and screenshots are verified manually in RimWorld, outside tests.

Test through the public CLI and files. Keep test switches and test-only dependencies out of the product. Use `.work/` for scratch files.

Report scenarios, failures, skips, blockers, session path and numbered Run paths. Distinguish launch readiness, game exit and test verdict.

## CLI and skill

- Edit parsing in `src/Rwh/Cli.cs` and command help in `src/Rwh/Help.cs`.
- Keep [SKILL.md](src/Rwh/Skill/SKILL.md) as an index. Put all C# scripting in [cs-scripting.md](src/Rwh/Skill/references/cs-scripting.md). Use signatures, short examples and inline comments. Omit `parents` in skill Markdown.
- Match `rwh --help TOPIC` to the installed reference verbatim after version substitution. Run `"${checks[@]}" help/root init/new-project`.

## Installers

Keep scripts ASCII, compatible with POSIX sh and Windows PowerShell 5.1, and free of test switches. Test Linux against a local `http.server` mirror. Verify architecture detection, user PATH and running executable replacement in the Windows VM.

## Releasing

Keep publish defaults in [Rwh.csproj](src/Rwh/Rwh.csproj). Pass the tag’s SemVer only via `-p:Version`. Match `Wire.Version` to `MAJOR.MINOR.PATCH` and include `+commit` in `rwh --version`.

On Linux, date the [changelog](CHANGELOG.md) entry and run affected tests. Publish from a clean tree with HEAD pushed.

```bash
python scripts/release.py vX.Y.Z --dry-run  # build and verify all four targets
python scripts/release.py vX.Y.Z            # test, tag, upload and publish
```

Resume interrupted drafts with `--resume`. Never move tags or overwrite releases. Ship fixes as patch releases.

After publishing, test both installers in scratch directories and verify `rwh --version`.
