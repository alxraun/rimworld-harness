// parents: @.frostline/graph/m-help.xml, @.frostline/graph/m-skill.xml
using System.Security.Cryptography;
using Rwh.Mods;
using Rwh.Protocol;

namespace Rwh;

// Offline discovery. The root text is one screen and only lists commands, common
// flags and where to learn more; each command owns its dedicated page; the agent
// references are served verbatim. Nothing repeats another layer.
static class Help
{
    public static readonly string[] Commands = ["init", "run", "stop", "status", "exec", "update-mods", "reset", "clean"];
    public static readonly string[] Topics = ["cli", "configuration", "cs-scripting"];
    // Helper library of m-rwh-lib: one self-contained csx module per static class, installed under lib/.
    public static readonly string[] Lib = ["RwhTime", "RwhGame", "RwhPawns", "RwhThings", "RwhSnapshot", "RwhInput", "RwhScreen"];

    static string Reference(string topic)
    {
        using var reader = new StreamReader(typeof(Help).Assembly.GetManifestResourceStream("Skill." + topic + ".md")!);
        return reader.ReadToEnd();
    }

    static string Module(string name)
    {
        using var reader = new StreamReader(typeof(Help).Assembly.GetManifestResourceStream("Skill.lib/" + name + ".csx")!);
        return reader.ReadToEnd();
    }

    static string Render(string text)
    {
        text = text.Replace("{version}", Wire.Version);
        return text.EndsWith("\n", StringComparison.Ordinal) ? text : text + "\n";
    }

    public static string Text(string command) => Render(command.Length == 0 ? Root : Pages[command]);

    public static string Topic(string topic)
    {
        if (!Topics.Contains(topic)) throw new Failure("INVALID_ARGUMENT", $"Unknown help topic {topic}. Available topics: " + string.Join(", ", Topics) + ".");
        return Render(Reference(topic));
    }

    const string Root = """
    RimWorldHarness {version} — prepare mod projects, run C# against a live RimWorld and inspect the evidence.

    Usage: rwh COMMAND [--json] [-q|--quiet] [-v|--verbose] [--config FILE] [-- ARG...]
    Common flags go before or after COMMAND. Paths in arguments resolve from the
    invocation directory; the nearest rwh.yaml upwards defines the project.

      rwh init          prepare a private game copy, dependencies and project Skill
      rwh run           launch the game, return at technical readiness
      rwh status        report the active or last Run
      rwh stop          exit the game without saving and finalize the Run
      rwh exec CODE     run C# in the live game
      rwh update-mods   refresh Workshop and GitHub mod dependencies
      rwh reset         recreate AppData and the working Mods directory
      rwh clean         remove .rwh/ and the project Skill

    --json prints one UTF-8 object on stdout, including failures. Plain mode shows
    key stages on stderr; -q hides them, -v adds per-item detail there. exec is
    quiet by default. --config FILE replaces the whole manifest without moving the root.
    --help works globally and per command; help never touches the project.
    --version prints the SemVer of this build; --json adds commit and interface.

    More: rwh COMMAND --help for every command above; rwh --help cli,
    rwh --help configuration or rwh --help cs-scripting for full references.

    Exit 0 success, 1 failure, 2 INVALID_ARGUMENT, 130 INTERRUPTED. init, run,
    mutating update-mods, reset and clean require an idle stand (STAND_BUSY).
    Failures use stable error codes with a message; see rwh --help cli.
    """;

    static readonly Dictionary<string, string> Pages = new()
    {
        ["init"] = """
        rwh init — prepare the stand

        rwh init [--game-path DIR | --source steamcmd] [--steamcmd-path FILE] [--steam-username NAME]

        Options
          --game-path DIR      copy a licensed native RimWorld installation from DIR
          --source steamcmd    download the game through SteamCMD instead
          --steamcmd-path FILE locate SteamCMD (else RWH_STEAMCMD_PATH, then PATH)
          --steam-username NAME Steam account name whose saved SteamCMD session to use
                               (else RWH_STEAM_USERNAME); Workshop items need none

        Examples
          rwh init --game-path /games/RimWorld
          rwh init --source steamcmd
          rwh init --source steamcmd --steam-username alice
          rwh init                          # reuse the saved source, refresh

        Constraints
          Idle stand required (STAND_BUSY).
          Source priority: explicit --game-path | --source steamcmd, then the saved
          choice, then RWH_GAME_PATH, then local discovery. An unavailable selection
          fails (GAME_NOT_FOUND, SOURCE_UNAVAILABLE); there is no implicit download.
          RimWorld 1.7+ required; GAME_VERSION_MISMATCH names found and required
          versions. An optional manifest game.version must match whole components.
          First init creates rwh.yaml in cwd (registering ./About/About.xml once when
          present) and appends .rwh/ to .gitignore, only inside a git repository and
          only when .rwh/ is not ignored already; a tracked .rwh/ is reported as a
          warning. Re-init never rewrites the manifest, preserves user data and
          changes nothing when everything is current.
          SteamCMD reuses the saved session of --steam-username, or an imported
           RWH_STEAM_CONFIG_FILE or (Unix only) RWH_STEAM_CONFIG_BASE64; no prompts,
           never both. RWH reads no Steam or SteamCMD configuration by itself.
           Workshop items download anonymously unless a name or config is given;
           the game download needs one of them (STEAM_AUTH_REQUIRED).
          Installs .agents/skills/rwh/ idempotently and retires only unchanged
          legacy references it bundled itself.

        Errors: STAND_BUSY GAME_NOT_FOUND GAME_VERSION_MISMATCH STEAM_AUTH_REQUIRED
        SOURCE_UNAVAILABLE. Manifest fields: rwh --help configuration.
        """,
        ["run"] = """
        rwh run — launch the game and return at technical readiness

        rwh run [--profile NAME] [--with ID]... [--without ID]... [--steamcmd-path FILE] [--steam-username NAME] [-- ARG...]

        Options
          --profile NAME       profile from the manifest (default: default)
          --with ID            add one mod or DLC packageId for this Run, repeatable
          --without ID         remove one from the selection, repeatable
          --steamcmd-path FILE locate SteamCMD for prepared remote mods
          --steam-username NAME Steam account name for Workshop downloads in beforeRun
          -- ARG...            literal arguments appended to game.args, no expansion

        Examples
          rwh run
          rwh run --profile testing -- -NoWindow
          rwh run --with author.localmod --without author.workshopmod
          rwh run -- -Headless

        Constraints
          Idle stand required (STAND_BUSY); the Run freezes manifest, selection and
          hooks until finalization. Core and RWH Runtime are always added. Repeated
          flags are idempotent; a conflicting pair for one ID fails; project order is
          kept; dependencies are never repaired automatically. Reserved game
          arguments are refused (-mod=, -savedatafolder=, -NoFileLog); -NoWindow and
          -Headless are mutually exclusive.
          Success is technical readiness only, not scene or test success.
          RUN_TIMEOUT ends the client wait while startup continues. Ctrl+C leaves an
          accepted Run active. MOD_LIST_MISMATCH keeps the game for diagnosis.
          GAME_EXITED_BEFORE_READY reports exitCode when known.
          Linux sandbox needs bwrap and user namespaces (SANDBOX_UNAVAILABLE);
          Windows AppContainer and macOS Seatbelt are experimental. Trusted code
          only; outbound network stays allowed.

        Evidence: .rwh/runs/NNNN/logs/Player.log (raw, live), logs/rwh.log,
        screenshots/, and .rwh/runs/latest from the project root. Errors: STAND_BUSY
        SANDBOX_UNAVAILABLE HOOK_FAILED HOOK_TIMEOUT HOOK_OUTCOME_UNKNOWN
        GAME_START_FAILED GAME_EXITED_BEFORE_READY MOD_LIST_MISMATCH RUN_TIMEOUT
        RUN_CANCELLED. Profiles and hooks: rwh --help configuration.
        """,
        ["stop"] = """
        rwh stop — exit the game without saving and finalize the Run

        rwh stop

        Examples
          rwh stop
          rwh stop --json

        Constraints
          Uses local stand state only and works with an invalid manifest.
          Cancels preparation or requests game exit without saving, forces the exit
          after the stop timeout and waits for every afterStop command.
          Repeating stop is safe: a free stand reports reason alreadyIdle with exit 0.
          Success means the Run finalized (finished, failed or stopped), not that the
          game session itself succeeded.

        Returns run, state, reason, forced, exitCode, log and runError when present.
        Errors: STOP_FAILED HOOK_FAILED HOOK_TIMEOUT IO_ERROR.
        """,
        ["status"] = """
        rwh status — report the active or last Run

        rwh status

        Examples
          rwh status
          rwh status --json

        Constraints
          Uses local stand state only and works with an invalid manifest.
          Reports the numbered Run even after it ended; before the first accepted Run
          state is idle and run, startedAt, exitCode, log, responsive and execState
          are null.
          ready means technical readiness happened at least once. responsive is the
          current game-thread probe; execState is idle, running or cancelling while a
          session is live. busy stays true through finalization.
          A successful status may report state failed and a nonzero exitCode; always
          inspect runError and the log.

        Returns run, state, busy, ready, responsive, execState, startedAt (UTC
        RFC3339), exitCode, log and runError with code, message and details.
        Errors: IO_ERROR.
        """,
        ["exec"] = """
        rwh exec — run C# in the live game

        rwh exec [--timeout SECONDS] [--file FILE | CODE]

        Options
          --timeout SECONDS  per-call limit in seconds, 0 disables (default: manifest
                             timeouts.exec); the clock starts at acceptance
          --file FILE        read the source from FILE relative to invocation cwd
          CODE               the script as one argument

        Examples
          rwh exec 'Console.WriteLine(Current.ProgramState);'
          rwh exec --file scenario.csx
          rwh exec --json --timeout 15 <<'CS'
          await Rwh.WaitFrames(2);
          Console.WriteLine(Current.ProgramState);
          CS

        Constraints
          Exactly one source: CODE, --file or redirected stdin. With a terminal
          attached and none given the command fails immediately (INVALID_ARGUMENT).
          A live game is required (RUNTIME_UNAVAILABLE); one script at a time
          (EXEC_BUSY). Each call compiles fresh (COMPILE_ERROR); unhandled failures
          are SCRIPT_ERROR or a specific Runtime code. Implicit imports and the
          Runtime API apply; #load reads trusted sources only; #r is unsupported.
          Timeout, Ctrl+C or disconnect request cooperative cancellation; game
          changes made before cancellation persist.

        With --json, stdout and stderr are returned as separate strings including
        fragments before a timeout. Full API, imports and cancellation:
        rwh --help cs-scripting.
        """,
        ["update-mods"] = """
        rwh update-mods — refresh remote mod dependencies

        rwh update-mods [--check] [--steamcmd-path FILE] [--steam-username NAME] [ID...]

        Options
          --check              report newer versions without changing anything;
                               also allowed while a Run is active
          --steamcmd-path FILE locate SteamCMD
          --steam-username NAME Steam account name for Workshop downloads
          ID...                restrict to these packageIds of the effective manifest

        Examples
          rwh update-mods --check
          rwh update-mods
          rwh update-mods author.githubmod

        Constraints
          Updates prepared Workshop entries and reports newer GitHub releases
          (versions pinned by exact tag in the manifest). No fetch outside declared
          remote sources; no profile selection and no --missing switch. Without
          remote sources the result list is empty.
          Mutating updates require an idle stand (STAND_BUSY); --check does not.
          Partial failure keeps every per-packageId result and exits 1.

        Each result carries packageId and status current, available (with current
        and latest), updated, skipped or failed (with error and message).
        Errors: STAND_BUSY UPDATE_FAILED plus per-result codes such as MOD_NOT_FOUND
        CHECKSUM_MISMATCH CACHE_INVALID. Sources: rwh --help configuration.
        """,
        ["reset"] = """
        rwh reset — recreate AppData and the working Mods directory

        rwh reset [--yes]

        Examples
          rwh reset
          rwh reset --yes

        Constraints
          Requires an idle stand (STAND_BUSY), checked before confirmation; --yes
          never bypasses it.
          Without --yes: warn about saved games, list the targets and return
          CONFIRMATION_REQUIRED with exit 1. Never prompts, with or without a TTY.
          With --yes: deletes saves, recreates .rwh/game/AppData/ and the standard
          .rwh/game/RimWorld/Mods/ and clears sync marks. The installation, sources,
          cache, history, manifest and Skill are kept.

        Returns reset with the recreated resource list and warnings.
        Errors: STAND_BUSY IO_ERROR.
        """,
        ["clean"] = """
        rwh clean — remove the stand and the project Skill

        rwh clean [--yes]

        Examples
          rwh clean
          rwh clean --yes

        Constraints
          Requires an idle stand (STAND_BUSY), checked before confirmation; --yes
          never bypasses it.
          Without --yes: warn about saved games, list the targets and return
          CONFIRMATION_REQUIRED with exit 1. Never prompts, with or without a TTY.
          With --yes: removes .rwh/ (including history) and .agents/skills/rwh/ plus
          project sandbox resources such as /tmp/rwh-<group>. The manifest, other
          Skills, user files and the original game installation are kept.

        Returns removed with the removed resource list and warnings.
        Errors: STAND_BUSY IO_ERROR.
        """,
    };

    // SHA-256 of the legacy reference files this product once installed, with the
    // version in the first heading normalized back to the {version} placeholder.
    // Install retires an installed legacy file only when it matches one of these
    // exactly; any user edit keeps the file.
    static readonly Dictionary<string, string> Legacy = new()
    {
        ["scripting"] = "daaabb32dcc5625933364f845ff4e970c371c3492886f9d37186a20d48e6b9b9",
        ["computer-use"] = "2abbb865b1e37e7671d65de990e740a780deddce9a2cb6766d897ac05967c9cb",
        ["profiling"] = "a091d141185cc8abaf4a5108beb28620a65c149da1f95f4371dea9ed0181fcad",
    };

    public static bool Install(Action<string> log)
    {
        const string dir = ".agents/skills/rwh/";
        Directory.CreateDirectory(dir + "references");
        Directory.CreateDirectory(dir + "lib");
        bool changed = false;
        var files = new List<(string Path, string Body)>();
        foreach (string topic in Topics) files.Add((dir + "references/" + topic + ".md", Reference(topic)));
        files.Add((dir + "SKILL.md", Reference("SKILL")));
        foreach (string name in Lib) files.Add((dir + "lib/" + name + ".csx", Module(name)));
        foreach (var (path, body) in files)
        {
            LocalSource.CheckPath(path);
            string text = Render(body);
            if (File.Exists(path) && File.ReadAllText(path) == text) continue;
            File.WriteAllText(path, text); log(path); changed = true;
        }
        // Retire only unchanged copies of the previous bundled references.
        foreach (string topic in Legacy.Keys)
        {
            string path = dir + "references/" + topic + ".md";
            LocalSource.CheckPath(path);
            if (!File.Exists(path)) continue;
            string text = VersionPlaceholder(File.ReadAllText(path));
            string hash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
            if (hash != Legacy[topic]) continue;
            File.Delete(path); log(path); changed = true;
        }
        return changed;
    }

    static System.Text.RegularExpressions.Regex VersionPattern { get; } = new(@"\b\d+\.\d+\.\d+\b", System.Text.RegularExpressions.RegexOptions.Compiled);
    // Only the first heading carries the interface version; the body never does.
    static string VersionPlaceholder(string text)
    {
        int end = text.IndexOf('\n');
        string first = end < 0 ? text : text[..end];
        return VersionPattern.Replace(first, "{version}") + (end < 0 ? "" : text[end..]);
    }
}
