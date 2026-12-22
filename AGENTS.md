# RimWorldHarness

RimWorldHarness lets coding agents develop, test and profile RimWorld mods in isolated game sessions.

## Build and test

Use the SDK pinned in [global.json](global.json). Rebuild the host after runtime changes. It embeds the runtime bundle.

```bash
# Linux, Bash, repository root
dotnet build src/RWH -m:1 --disable-build-servers
dotnet build tests/E2E -m:1 --disable-build-servers
dotnet publish tests/Fixture -m:1 --disable-build-servers -p:PublishSingleFile=false -o .work/e2e/pub/fixture

suite=(tests/E2E/bin/Debug/net10.0/E2E "$PWD/src/RWH/bin/Debug/net10.0/rwh" "$PWD/.work/e2e/pub/fixture/RimWorld")
"${suite[@]}" --list
"${suite[@]}" A
```

Select [affected scenarios](tests/README.md). A covers offline checks, B the sandboxed fixture, C real RimWorld or external services. Verify game APIs in RimWorld and enable rendering for UI checks.

Test through the public CLI and files. Keep test switches and test-only dependencies out of the product. Use `.work/` for scratch files.

Report scenarios, failures, skips, blockers, session path and numbered Run paths. Distinguish launch readiness, game exit and test verdict.

## CLI and skill

- Edit parsing in `src/RWH/Cli.cs` and command help in `src/RWH/Help.cs`.
- Keep [SKILL.md](src/RWH/Skill/SKILL.md) as an index. Put all C# scripting in [cs-scripting.md](src/RWH/Skill/references/cs-scripting.md). Use signatures, short examples and inline comments. Omit `parents` in skill Markdown.
- Match `rwh --help TOPIC` to the installed reference verbatim after version substitution. Run `"${suite[@]}" help/root init/new-project`.

## Installers

Keep scripts ASCII, compatible with POSIX sh and Windows PowerShell 5.1, and free of test switches. Test Linux against a local `http.server` mirror. Verify architecture detection, user PATH and running executable replacement in the Windows VM.

## Releasing

Keep publish defaults in [RWH.csproj](src/RWH/RWH.csproj). Pass the tag’s SemVer only via `-p:Version`. Match `Wire.Version` to `MAJOR.MINOR.PATCH` and include `+commit` in `rwh --version`.

On Linux, date the [changelog](CHANGELOG.md) entry and run affected tests. Publish from a clean tree with HEAD pushed.

```bash
python scripts/release.py vX.Y.Z --dry-run  # build and verify all four targets
python scripts/release.py vX.Y.Z            # test, tag, upload and publish
```

Resume interrupted drafts with `--resume`. Never move tags or overwrite releases. Ship fixes as patch releases.

After publishing, test both installers in scratch directories and verify `rwh --version`.
