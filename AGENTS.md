# RimWorldHarness

RWH lets coding agents develop, test and profile mods in isolated RimWorld sessions.

## Development

Use the SDK pinned in [global.json](global.json). Run commands from the repository root.

```sh
dotnet build
dotnet run --project tests/Rwh.E2ETests -- quick
dotnet run --project tests/Rwh.E2ETests -- affected
```

- Follow the [Frostline contracts](.frostline/graph/p-rwh.xml). Keep source `parents`, codemaps and scenario references aligned with changes.
- Test through the public CLI and files. Keep test-only behavior out of the product. See [E2E tests](tests/README.md) for selection and evidence.
- Use `.work/` for scratch files. Report scenarios, failures, skips, blockers and paths to the session and numbered Runs. Distinguish readiness, process exit and test verdict.

## Distribution

- Keep [SKILL.md](src/Rwh/Skill/SKILL.md) as an index. Put C# scripting guidance in [cs-scripting.md](src/Rwh/Skill/references/cs-scripting.md). Omit `parents` in Skill Markdown. Keep topic help identical to installed references after version substitution.
- Keep installers ASCII and compatible with POSIX sh and Windows PowerShell 5.1. Test against a local HTTP mirror on Linux and verify architecture, PATH and executable replacement in the Windows VM.
- Keep publish defaults in [Rwh.csproj](src/Rwh/Rwh.csproj). Date the [changelog](CHANGELOG.md) and use [release.py](scripts/release.py) with `--dry-run` before publishing. Never move tags or overwrite releases. Verify both installers and `rwh --version` after publishing.
