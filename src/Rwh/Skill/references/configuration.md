# Configuration · {version}

## Bootstrap

```sh
rwh init --game-path DIR     # licensed native RimWorld 1.7+
rwh init --source steamcmd   # explicit download
rwh init                     # reuse source, refresh game, dependencies and skill
```

```text
Game source    explicit > last successful > RWH_GAME_PATH > local detection
               unavailable selection fails; no implicit game download
SteamCMD       --steamcmd-path > RWH_STEAMCMD_PATH > PATH
Steam auth     --steam-username NAME or RWH_STEAM_USERNAME: the saved SteamCMD session of
               that account; or an imported RWH_STEAM_CONFIG_FILE (path to config.vdf)
               or RWH_STEAM_CONFIG_BASE64 (Unix only: Windows limits values to 32767 chars)
               renew externally; no passwords; never both; RWH reads no Steam config itself
Workshop       anonymous without a name or config; the game download needs one of them
First init     missing rwh.yaml: detect ./About/About.xml once or use empty default
Re-init        preserve YAML, Mods, AppData and Run history
Git            track rwh.yaml; ignore .rwh/
```

## rwh.yaml

```yaml
profiles:
  default: []  # minimum manifest
```

```yaml
# Full example. Replace sample IDs and sources. Paths relative to project root.
game:
  version: "1.7"       # match whole version components
  branch: public       # SteamCMD only, default public
  dlc: []              # all | list of DLC package IDs
  args: []             # before CLI args following --
mods:                  # unique packageId from About/About.xml, one source per mod
  author.localmod:
    path: .
    exclude: [Source/, Tests/]  # / separator, * within component, ** across, trailing / subtree
    # .git and .rwh always excluded; Git ignore rules unused
  author.workshopmod:
    workshop: 1234567890       # positive item ID
  author.githubmod:
    github: author/repository
    version: "v1.2.0"          # exact tag
    asset: MyMod.zip           # required for multiple ZIP, tgz or tar.gz candidates
    # sha256: "<64 hex digits>"
profiles:                      # independent ordered lists of declared IDs
  default: [author.localmod]   # required
  testing: [author.localmod, author.workshopmod, author.githubmod]
hooks:                         # default [] each
  beforeRun:
    - dotnet build -c Release
  afterStop: []
runs:
  keep: 5                      # default; 0 disables rotation
timeouts:                      # default integer seconds; 0 disables except stop
  run: 300                     # from game process creation
  exec: 60                     # from script acceptance
  stop: 30                     # positive grace period before forced exit
  hook: 120                    # per command, including afterStop
```

GitHub release assets must use HTTPS. Per archive, RWH accepts up to 2 GiB downloaded, 16 GiB extracted and 250,000 entries.

## Build paths

```text
.rwh/game/RimWorld/         game assemblies
.rwh/mods/<packageId>/      downloaded mod references
.rwh/game/RimWorld/Mods/    selected copies; local sync compares size + mtime
.rwh/game/AppData/          persistent AppData and Temp
```

## Execution order

```text
init + run   prepare ALL remote mods, including inactive ones; offline reuse needs intact files
run          freeze manifest, args and hooks through finalization
beforeRun    stop on first failure
sync         copy selected mods after build
launch       RWH adds Core, selected DLC and RWH Runtime
afterStop    run every command after any game exit; skip if process never created
```

Hooks execute automatically as the host user outside the sandbox. Trust the project before launch.

```text
cwd          project root, fresh shell per command
Linux/macOS  /bin/sh -c
Windows      cmd.exe /d /s /c
result       exit code determines success; output and exit codes in logs/rwh.log
```
