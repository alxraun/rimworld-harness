// parents: @.frostline/graph/s-cli.xml, @.frostline/graph/s-workspace.xml, @.frostline/graph/m-configuration.xml, @.frostline/graph/m-output.xml
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Rwh.E2ETests;

// Group A: offline scenarios that need no sandbox. Every expectation comes from the
// Frostline statements cited in CliTests.cs (m-commands, m-output, m-configuration,
// m-project, m-help, m-run-state); results.json repeats them per outcome.
public static class CliTests
{
    static string[] Commands => ["init", "run", "stop", "status", "exec", "update-mods", "reset", "clean"];

    static string[] Details(JsonObject response) =>
        response["details"]?.AsArray().Select(d => $"{(string?)d!["field"]}|{(string?)d!["code"]}|{(string?)d!["message"]}").ToArray() ?? [];

    static void Detail(JsonObject response, string field, string code, params string[] words)
    {
        var matches = Details(response).Where(d => d.StartsWith(field + "|")).ToArray();
        Cli.Check(matches.Length > 0 && matches.All(d => d.Split('|')[1] == code) && words.All(w => matches.Any(m => m.Contains(w))),
            $"details report {field} with {code}" + (words.Length == 0 ? "" : $" mentioning {string.Join(", ", words)}"), $"{field} {code} {string.Join(" ", words)}", string.Join("\n", Details(response)));
    }

    // -------------------------------------------------------------------------------- help
    // scenario: help/root
// summary: self-contained --help for every command, JSON/plain, offline usage
// requires: cli sandbox
// verifies: m-help.topics, m-help.parity, m-commands.options
    public static async Task Help()
    {
        string[] expected = ["init", "run", "stop", "status", "exec", "update-mods", "reset", "clean"];
        var root = await Cli.Call("--help", "--json");
        string help = (string?)root["help"] ?? "";
        string[] lines = help.Split('\n');
        Cli.Check(lines.Length <= 30, "root help fits one screen", "<= 30 lines", $"{lines.Length} lines");
        Cli.Check(Regex.IsMatch(help, @"\b\d+\.\d+\.\d+\b"), "root help states the interface version", "major.minor.build", help[..Math.Min(300, help.Length)]);
        foreach (string c in expected) Cli.Check(help.Contains("rwh " + c, StringComparison.Ordinal), $"root help lists rwh {c}", "rwh " + c, help);
        foreach (string token in new[] { "--json", "--verbose", "--config", "--help", "STAND_BUSY", "130 INTERRUPTED", "INVALID_ARGUMENT" })
            Cli.Check(help.Contains(token, StringComparison.Ordinal), $"root help mentions {token}", token, help);
        foreach (string topic in new[] { "rwh --help cli", "rwh --help configuration", "rwh --help cs-scripting" })
            Cli.Check(help.Contains(topic, StringComparison.Ordinal), $"root help points to {topic}", topic, help);
        Cli.Check(!help.Contains("CONFIRMATION_REQUIRED", StringComparison.Ordinal) && !help.Contains("DPA_UNAVAILABLE", StringComparison.Ordinal),
            "the root does not duplicate reference details (targets, error catalogs)", "absent", help);
        Cli.Check(!Stand.Exists(".rwh") && !Stand.Exists("rwh.yaml"), "--help performs no operation", "no project files", Stand.Project);

        var plain = await Cli.Plain("--help");
        Cli.Check(plain.Code == 0 && plain.Stdout.Trim() == help.Trim() && plain.Stderr.Length == 0, "plain --help prints the help text itself", help[..80] + "…", plain);
        Cli.Check(help.Contains("--version", StringComparison.Ordinal), "root help mentions --version", "--version", help);

        // --version reports the build: SemVer (prerelease kept, commit appended after +),
        // --json adds commit and the CLI<->Runtime interface version. It performs no operation.
        var version = await Cli.Call("--version", "--json");
        string product = (string?)version["version"] ?? "";
        string interfaceVersion = Regex.Match(help, @"^RimWorldHarness (\d+\.\d+\.\d+)").Groups[1].Value;
        Cli.Check(Regex.IsMatch(product, @"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?(\+[0-9a-f]{7,40})?$"), "--version reports SemVer with an optional commit", "x.y.z[-pre][+sha]", product);
        Cli.Equal(interfaceVersion, (string?)version["interface"], "--version interface equals the version in the root help");
        Cli.Check(product.Split(['-', '+'])[0] == interfaceVersion, "product version extends the interface version (prerelease or commit suffix only)", interfaceVersion, product);
        Cli.Check((string?)version["commit"] == (product.Contains('+') ? product[(product.IndexOf('+') + 1)..] : null), "commit is the build metadata of the product version", product, version["commit"]);
        var plainVersion = await Cli.Plain("--version");
        Cli.Check(plainVersion.Code == 0 && plainVersion.Stdout.Trim() == product && plainVersion.Stderr.Length == 0, "plain --version prints only the product version", product, plainVersion);
        Cli.Check(!Stand.Exists(".rwh") && !Stand.Exists("rwh.yaml"), "--version performs no operation", "no project files", Stand.Project);
        await Cli.Fail("INVALID_ARGUMENT", "--version", "run");
        await Cli.Fail("INVALID_ARGUMENT", "--version", "--help");
        await Cli.Fail("INVALID_ARGUMENT", "--version", "--config", "rwh.yaml");

        // Each command has its own dedicated page with syntax, options, examples and
        // constraints; no page repeats the root.
        var topics = new Dictionary<string, string[]>
        {
            ["init"] = ["--game-path", "--source steamcmd", "RWH_GAME_PATH", "GAME_VERSION_MISMATCH", "rwh.yaml", ".agents/skills/rwh", "rwh --help configuration"],
            ["run"] = ["--profile", "--with", "--without", "latest", "RUN_TIMEOUT", "rwh --help configuration"],
            ["stop"] = ["afterStop", "alreadyIdle", "finaliz"],
            ["status"] = ["execState", "responsive", "runError"],
            ["exec"] = ["--timeout", "stdin", "#load", "EXEC_BUSY", "COMPILE_ERROR", "rwh --help cs-scripting"],
            ["update-mods"] = ["--check", "current", "available", "UPDATE_FAILED"],
            ["reset"] = ["--yes", "CONFIRMATION_REQUIRED", "AppData"],
            ["clean"] = ["--yes", ".rwh/", "Skill"],
        };
        foreach (var (command, tokens) in topics)
        {
            var json = await Cli.Call(command, "--help", "--json");
            string text = (string?)json["help"] ?? "";
            Cli.Check(!text.StartsWith(help, StringComparison.Ordinal) && !text.Contains("Usage: rwh COMMAND", StringComparison.Ordinal),
                $"rwh {command} --help is a dedicated page that does not repeat the root help", "standalone page", text[..Math.Min(text.Length, 200)]);
            Cli.Check(text.Contains($"rwh {command}", StringComparison.Ordinal), $"rwh {command} --help shows its own syntax", "rwh " + command, text);
            foreach (string token in tokens) Cli.Check(text.Contains(token, StringComparison.Ordinal), $"rwh {command} --help mentions {token}", token, text[..Math.Min(text.Length, 400)]);
            var again = await Cli.Call("--help", command, "--json");
            Cli.Equal(text, (string?)again["help"], $"rwh --help {command} equals rwh {command} --help");
        }

        // Reference topics render the embedded Skill references verbatim.
        foreach (string topic in new[] { "cli", "configuration", "cs-scripting" })
        {
            var json = await Cli.Call("--help", topic, "--json");
            string text = (string?)json["help"] ?? "";
            Cli.Check(text.Length > 1000 && !text.Contains("{version}", StringComparison.Ordinal) && Regex.IsMatch(text, @"\b\d+\.\d+\.\d+\b"),
                $"rwh --help {topic} renders the embedded reference with the version substituted", "version substituted", text[..Math.Min(text.Length, 200)]);
            Cli.Check(text.EndsWith("\n", StringComparison.Ordinal) && !text.EndsWith("\n\n", StringComparison.Ordinal),
                $"the {topic} reference ends with exactly one newline", "single trailing \\n", text[^12..]);
            var plainTopic = await Cli.Plain("--help", topic);
            Cli.Check(plainTopic.Code == 0 && plainTopic.Stdout == text && plainTopic.Stderr.Length == 0,
                $"plain rwh --help {topic} equals the JSON help exactly, including the final newline", "verbatim", plainTopic.Stdout == text ? "equal" : plainTopic.Stdout[^40..] + " vs " + text[^40..]);
        }
        var bad = await Cli.Fail("INVALID_ARGUMENT", "--help", "frobnicate");
        Cli.Check(((string?)bad["message"])!.Contains("cli", StringComparison.Ordinal) && ((string?)bad["message"])!.Contains("cs-scripting", StringComparison.Ordinal),
            "an invalid help topic is rejected with the list of valid topics", "INVALID_ARGUMENT naming topics", bad["message"]);
        await Cli.Fail("INVALID_ARGUMENT", "--help", "cli", "configuration");

        var after = await Cli.Call("--json", "exec", "--help");
        Cli.Check(after["help"] != null, "common flags are accepted after the command", "help field", after);

        // Help does not read the manifest: a broken rwh.yaml does not stop it.
        Stand.Manifest("this: [is not valid");
        await Cli.Call("status", "--help");
        string nop = Stand.ScenarioAt("noproject");
        Directory.CreateDirectory(nop);
        var away = await Cli.Raw(true, "", nop, "--help");
        Cli.Check(away.Code == 0 && away.Json?["help"] != null, "help works outside any project", "exit 0 with help", away);
        var awayTopic = await Cli.Raw(true, "", nop, "--help", "cs-scripting");
        Cli.Check(awayTopic.Code == 0 && awayTopic.Json?["help"] != null, "topic help works outside any project", "exit 0 with help", awayTopic);
    }

    // -------------------------------------------------------------------------------- exit codes
    // scenario: cli/exit-codes
// summary: 0/1/2/130 exit codes, INVALID_ARGUMENT syntax errors, PROJECT_NOT_FOUND, Ctrl+C INTERRUPTED
// requires: cli sandbox
// verifies: m-output.exit, m-output.exit-check, m-output.project-errors
    public static async Task ExitCodes()
    {
        // 2 INVALID_ARGUMENT: syntax, unknown commands and options, incompatible inputs (07.28).
        await Cli.Fail("INVALID_ARGUMENT", "frobnicate");
        await Cli.Fail("INVALID_ARGUMENT", "--nope");
        await Cli.Fail("INVALID_ARGUMENT", "--json", "--json");
        await Cli.Fail("INVALID_ARGUMENT", "--config");
        await Cli.Fail("INVALID_ARGUMENT", "init", "--game-path", Cli.Install, "--source", "steamcmd");
        await Cli.Fail("INVALID_ARGUMENT", "init", "--source", "github");
        await Cli.Fail("INVALID_ARGUMENT", "init", "--profile", "x");
        await Cli.Fail("INVALID_ARGUMENT", "init", "extra");
        await Cli.Fail("INVALID_ARGUMENT", "--source", "steamcmd", "init");
        await Cli.Fail("INVALID_ARGUMENT", "exec", "a", "b");
        await Cli.Fail("INVALID_ARGUMENT", "exec", "--file", "a.csx", "b");
        await Cli.Fail("INVALID_ARGUMENT", "exec", "--file", "a.csx", "--file", "b.csx");
        await Cli.Fail("INVALID_ARGUMENT", "exec", "--timeout", "-1", "x");
        await Cli.Fail("INVALID_ARGUMENT", "exec", "--timeout", "1.5", "x");
        await Cli.Fail("INVALID_ARGUMENT", "exec", "--timeout", "abc", "x");
        await Cli.Fail("INVALID_ARGUMENT", "status", "--yes");
        await Cli.Fail("INVALID_ARGUMENT", "status", "extra");
        await Cli.Fail("INVALID_ARGUMENT", "update-mods", "--yes");
        await Cli.Fail("INVALID_ARGUMENT", "run", "--profile");
        var last = await Cli.Raw(true, "", null, "frobnicate");
        Cli.Check(last.Json?["message"]?.ToString() == "Unknown command frobnicate", "INVALID_ARGUMENT message names the problem", "Unknown command frobnicate", last);

        // 1 PROJECT_NOT_FOUND outside any project; status and stop need only local state (none here).
        string nop = Stand.ScenarioAt("noproject");
        Directory.CreateDirectory(nop);
        foreach (string[] command in new[] { new[] { "status" }, new[] { "stop" }, new[] { "run" }, new[] { "exec", "Console.WriteLine(1);" },
                     new[] { "reset", "--yes" }, new[] { "clean", "--yes" }, new[] { "update-mods" }, new[] { "init", "--config", "nope.yaml" }, new[] { "update-mods", "--check" } })
            await Cli.FailIn(nop, "PROJECT_NOT_FOUND", command);
        var plain = await Cli.Raw(false, "", nop, "status");
        Cli.Check(plain.Code == 1 && plain.Stdout.Length == 0 && plain.Stderr.Contains("PROJECT_NOT_FOUND", StringComparison.Ordinal) && plain.Stderr.Contains("rwh.yaml", StringComparison.Ordinal),
            "plain mode reports the code and message on stderr with exit 1", "stderr: missing manifest [PROJECT_NOT_FOUND]", plain);
        var plain2 = await Cli.Raw(false, "", null, "frobnicate");
        Cli.Check(plain2.Code == 2 && plain2.Stdout.Length == 0 && plain2.Stderr.Contains("INVALID_ARGUMENT", StringComparison.Ordinal), "plain INVALID_ARGUMENT exits 2", "exit 2", plain2);

        // 130 INTERRUPTED needs a live stand (exec checks for a live game before reading stdin), so
        // Ctrl+C is verified with the stand-in in run/interrupt (group B).
        await Cli.InitStand();
        await Cli.Fail("RUNTIME_UNAVAILABLE", "exec", "#load \"missing.csx\"");
        Cli.Note("130 INTERRUPTED (Ctrl+C) is verified in run/interrupt; exec without redirected stdin is verified in exec/arguments when the runner has terminal stdin");
    }

    // -------------------------------------------------------------------------------- plain output
    // scenario: cli/plain-output
// summary: plain command summaries, stderr diagnostics, stage lines, --quiet and --verbose progress
// requires: cli sandbox
// verifies: s-cli.feedback, m-output.exit-check
    public static async Task PlainOutput()
    {
        var verboseInit = await Cli.Plain("-v", "init", "--game-path", Cli.Install);
        string[] lines = verboseInit.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Cli.Check(verboseInit.Code == 0 && lines.Contains("✓ Project initialized") &&
            lines.Any(l => l.StartsWith("RimWorld", StringComparison.Ordinal) && l.Contains("1.7.") && l.EndsWith("(local)")) &&
            lines.Any(l => l.EndsWith(".agents/skills/rwh/SKILL.md", StringComparison.Ordinal)) &&
            !verboseInit.Stdout.Contains('{') && !verboseInit.Stdout.Contains('\x1b'),
            "redirected init prints a plain summary without ANSI", "local RimWorld 1.7.x, skill path", verboseInit);
        Cli.Check(verboseInit.Stderr.Contains("init in ", StringComparison.Ordinal) && verboseInit.Stderr.Contains("RimWorld", StringComparison.Ordinal) && verboseInit.Stderr.Contains("SKILL.md", StringComparison.Ordinal),
            "-v sends progress to stderr", "init in <dir>, file paths", verboseInit.Stderr);

        var jsonVerbose = await Cli.Raw(true, "", null, "--verbose", "init", "--game-path", Cli.Install);
        Cli.Check(jsonVerbose.Code == 0 && jsonVerbose.Json != null && jsonVerbose.Json["changed"]?.AsArray().Count == 0 && jsonVerbose.Stderr.Contains("init in ", StringComparison.Ordinal),
            "--json with --verbose: object on stdout, progress on stderr, repeat init changes nothing", "JSON + stderr progress", jsonVerbose);

        var plainInit = await Cli.Plain("init", "--game-path", Cli.Install);
        string[] stageLines = plainInit.Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Cli.Check(plainInit.Code == 0 && plainInit.Stdout.Contains("✓ Project is up to date", StringComparison.Ordinal) && stageLines.All(l => l.StartsWith("• ", StringComparison.Ordinal)),
            "plain init without flags writes only stage lines to stderr, each after its delay", "only '• …' lines", plainInit);
        var quietInit = await Cli.Plain("-q", "init", "--game-path", Cli.Install);
        Cli.Check(quietInit.Code == 0 && quietInit.Stdout.Contains("✓ Project is up to date", StringComparison.Ordinal) && quietInit.Stderr.Length == 0,
            "plain --quiet init prints only the result", "empty stderr", quietInit);
        var both = await Cli.Plain("-q", "-v", "init", "--game-path", Cli.Install);
        Cli.Check(both.Code == 2 && both.Stdout.Length == 0 && both.Stderr.Contains("mutually exclusive", StringComparison.Ordinal) && both.Stderr.Contains("[INVALID_ARGUMENT]", StringComparison.Ordinal),
            "--quiet with --verbose is INVALID_ARGUMENT", "exit 2", both);

        var status = await Cli.Plain("status");
        Cli.Check(status.Code == 0 && status.Stderr.Length == 0 && status.Stdout.Trim() == "○ No runs yet",
            "plain status before the first run", "○ No runs yet", status);
        var stop = await Cli.Plain("stop");
        Cli.Check(stop.Code == 0 && stop.Stdout.Contains("○ No active session", StringComparison.Ordinal), "plain stop on a free stand reports no active session", "○ No active session", stop);
        var reset = await Cli.Plain("reset");
        Cli.Check(reset.Code == 1 && reset.Stdout.Contains("targets:", StringComparison.Ordinal) && reset.Stderr.Contains("[CONFIRMATION_REQUIRED]", StringComparison.Ordinal) && reset.Stderr.Contains("saved games", StringComparison.Ordinal),
            "plain refusal prints the code and warning on stderr and the targets", "stderr [CONFIRMATION_REQUIRED], stdout targets:", reset);
        var update = await Cli.Plain("update-mods");
        Cli.Check(update.Code == 0 && update.Stdout.Trim() == "No mods to check.", "plain update-mods reports empty selection", "No mods to check.", update);

        // Control characters in diagnostic output (here a CLI-provided packageId that fails)
        // are escaped in plain mode while --json keeps the raw value. User script output and
        // raw logs are not routed through this path and stay verbatim.
        var plainBad = await Cli.Plain("update-mods", "weird\u0007id");
        Cli.Check(plainBad.Code == 1 && (plainBad.Stdout + plainBad.Stderr).Contains("weird\\u0007id", StringComparison.Ordinal) && !(plainBad.Stdout + plainBad.Stderr).Contains('\u0007'),
            "plain update-mods escapes control characters in a failed packageId", "weird\\u0007id [MOD_NOT_FOUND]", plainBad);
        var jsonBad = await Cli.Fail("UPDATE_FAILED", "update-mods", "weird\u0007id", "--json");
        Cli.Equal("weird\u0007id", (string?)jsonBad["results"]![0]!["packageId"], "--json keeps the raw packageId");
    }

    // -------------------------------------------------------------------------------- init: new project and repeat init
    // scenario: init/new-project
// summary: init on a clean project, repeat init keeps user data, root mod registration
// requires: cli sandbox
// verifies: p-rwh.new-project, m-project.creation, m-project.repeat, m-skill.files, m-game-installation.copy
    public static async Task InitNewProject()
    {
        string otherSkill = Stand.Write(".agents/skills/other/SKILL.md", "other skill\n");
        var initial = await Cli.InitStand();
        Cli.Equal("local", (string?)initial["source"], "init reports the local source");
        Cli.Equal(Install.Version, (string?)initial["version"], "init reports the actual version");
        Cli.Equal(".rwh/game/RimWorld/", (string?)initial["game"], "init reports the game directory");
        Cli.Equal(".rwh/game/RimWorld/Mods/", (string?)initial["mods"], "init reports the working Mods directory");
        Cli.Equal(".rwh/mods/", (string?)initial["dependencies"], "init reports the dependency directory");
        Cli.Equal(".agents/skills/rwh/SKILL.md", (string?)initial["skill"], "init reports the Skill path");
        var changed = initial["changed"]!.AsArray().Select(c => (string)c!).ToArray();
        Cli.Check(new[] { "game", "rwh.yaml", "skill" }.All(changed.Contains!), "first init reports every created resource", "game, rwh.yaml, skill", changed);
        Cli.Equal("mods: {}\nprofiles:\n  default: []\n", Stand.Text("rwh.yaml"), "init without a root mod writes the empty manifest (07.03)");
        Cli.Check(!Stand.Exists(".gitignore"), "init without a git repository does not create .gitignore");
        foreach (string f in new[] { "SKILL.md", "references/cli.md", "references/configuration.md", "references/cs-scripting.md" })
            Cli.Check(Stand.Exists(".agents/skills/rwh/" + f), $"init installs .agents/skills/rwh/{f}");
        Cli.Equal("other skill\n", File.ReadAllText(Stand.At(otherSkill)), "init leaves other Skills alone");
        string exe = Stand.At(".rwh/game/RimWorld/" + Install.Executable);
        Cli.Check(File.Exists(exe) && new FileInfo(exe).LinkTarget == null && Stand.Text(".rwh/game/RimWorld/Version.txt").StartsWith(Install.Version), "stand holds a real copy of the installation", exe);
        if (!OperatingSystem.IsWindows()) Cli.Check((File.GetUnixFileMode(exe) & UnixFileMode.UserExecute) != 0, "executable permission is preserved");
        Cli.Check(!Directory.Exists(Stand.At(".rwh/game/RimWorld/Mods/OriginalUserMod")) && Directory.Exists(Stand.At(".rwh/game/RimWorld/Mods")), "original user mods are not copied, working Mods exists");
        Cli.Check(Directory.Exists(Stand.At(".rwh/game/AppData/Temp")), "AppData/Temp is created");
        var source = Stand.Json(".rwh/state/source.json");
        Cli.Check((string?)source["kind"] == "local" && (string?)source["path"] == Cli.Install, "the local source choice is saved with its absolute path", Cli.Install, source);
        if (!Stand.Exists(".rwh/state/mods.json")) Cli.Note(".rwh/state/mods.json is not created by init when the manifest declares no remote mods (created lazily)");
        File.WriteAllText(Path.Combine(Cli.Install, "late.txt"), "added to the original after init");
        Cli.Check(!Stand.Exists(".rwh/game/RimWorld/late.txt"), "the stand does not follow later changes of the original");

        // Repeat init keeps user data, never rewrites the manifest, adds nothing twice.
        string custom = "# my notes\nmods: {}\nprofiles:\n  default: []\n";
        Stand.Manifest(custom);
        Stand.Write(".rwh/game/AppData/Config/user.xml", "<x/>");
        Stand.Write("notes.txt", "keep");
        var again = await Cli.InitStand();
        Cli.Check(again["changed"] is JsonArray { Count: 0 }, "repeat init reports no changes", "changed: []", again);
        Cli.Equal(custom, Stand.Text("rwh.yaml"), "repeat init never rewrites the manifest");
        Cli.Check(!Stand.Exists(".gitignore"), "repeat init still leaves .gitignore absent without git");
        Cli.Check(Stand.Exists(".rwh/game/AppData/Config/user.xml") && Stand.Exists("notes.txt"), "repeat init keeps user data");
        Cli.Equal("other skill\n", File.ReadAllText(Stand.At(otherSkill)), "repeat init leaves other Skills alone");

        const string skill = ".agents/skills/rwh/";
        string nav = Stand.Text(skill + "SKILL.md");
        foreach (var (topic, tokens) in new Dictionary<string, string[]>
        {
            ["cli"] = [.. Commands.Select(c => "rwh " + c), ".rwh/runs/", "EXEC_BUSY", "--json"],
            ["configuration"] = ["profiles:", "hooks:", "timeouts:", "RWH_GAME_PATH"],
            ["cs-scripting"] = ["using RwhRuntime", "#load", "WaitFrames", "WaitTicks", "CancellationToken",
                "Rwh.Screen", "Rwh.Mouse", "Rwh.Keyboard", "Rwh.DPA", "DpaSnapshot",
                "#load \".agents/skills/rwh/lib/", "RwhTime.Step", "RwhGame.Start", "RwhPawns.NextJob",
                "RwhThings.Spawn", "RwhSnapshot.Diff", "RwhInput.Click", "RwhScreen.Shot", "ChangeKind"]
        })
        {
            string path = $"references/{topic}.md";
            string body = Stand.Text(skill + path);
            Cli.Check(nav.Contains(path) && !body.Contains("parents:") && !body.Contains("{version}"), $"Skill links rendered {path}");
            foreach (string token in tokens) Cli.Check(body.Contains(token), $"{path} covers {token}");
        }
        // The helper library ships as csx modules next to the references; one file per static class.
        foreach (string module in new[] { "RwhTime", "RwhGame", "RwhPawns", "RwhThings", "RwhSnapshot", "RwhInput", "RwhScreen" })
        {
            string path = skill + "lib/" + module + ".csx";
            string body = Stand.Text(path);
            var classes = System.Text.RegularExpressions.Regex.Matches(body, @"static class (\w+)").Select(m => m.Groups[1].Value).ToList();
            Cli.Check(classes.Count == 1 && classes[0] == module, $"Skill lib/{module}.csx declares exactly one static class", string.Join(",", classes));
            Cli.Check(!System.Text.RegularExpressions.Regex.IsMatch(body, @"(?m)^\s*#load\b"), $"Skill lib/{module}.csx loads nothing on its own");
        }
        // Legacy migration: unchanged copies of references the old releases bundled
        // are retired on init; edited ones are kept untouched.
        Stand.Write(skill + "references/scripting.md", Legacy.Files["scripting"]);
        Stand.Write(skill + "references/computer-use.md", Legacy.Files["computer-use"].Replace("1.0.0", "9.9.9"));
        Stand.Write(skill + "references/profiling.md", Legacy.Files["profiling"] + "\nedited by the user\n");
        await Cli.InitStand();
        foreach (string old in new[] { "scripting", "computer-use" })
            Cli.Check(!Stand.Exists(skill + $"references/{old}.md"), $"init retires the unchanged legacy {old}.md (any installed version)");
        Cli.Check(Stand.Exists(skill + "references/profiling.md") && Stand.Text(skill + "references/profiling.md").EndsWith("edited by the user\n"),
            "an edited legacy reference is kept untouched");
        foreach (string old in new[] { "scripting", "computer-use" })
            Cli.Check(!Stand.Exists(skill + $"references/{old}.md"), $"no obsolete {old} reference");
        await Cli.InitStand();
        foreach (string old in new[] { "scripting", "computer-use" })
            Cli.Check(!Stand.Exists(skill + $"references/{old}.md"), $"repeat init stays clean (no duplicates, no resurrected legacy files)");
        Cli.Check(Stand.Text(skill + "references/profiling.md").EndsWith("edited by the user\n"), "repeat init still keeps the edited legacy reference");
        File.Delete(Stand.At(skill + "references/profiling.md"));

        // Topic parity: rwh --help <topic> renders exactly the installed reference.
        foreach (string topic in new[] { "cli", "configuration", "cs-scripting" })
        {
            var json = await Cli.Call("--help", topic, "--json");
            Cli.Equal(Stand.Text(skill + $"references/{topic}.md"), (string?)json["help"], $"rwh --help {topic} equals the installed references/{topic}.md");
        }
        foreach (string old in new[] { "scripting", "computer-use", "profiling" })
            Cli.Check(!Stand.Exists(skill + $"references/{old}.md"), $"no obsolete {old} reference");

        // A mod in the project root is registered only on creation.
        string modProject = Stand.ScenarioAt("modproject");
        Directory.CreateDirectory(Path.Combine(modProject, "About"));
        File.WriteAllText(Path.Combine(modProject, "About", "About.xml"), "<ModMetaData><name>Root</name><packageId>author.rootmod</packageId></ModMetaData>");
        var created = await Cli.CallIn(modProject, "init", "--game-path", Cli.Install);
        Cli.Check(created["changed"]!.AsArray().Any(c => (string?)c == "rwh.yaml") && File.ReadAllText(Path.Combine(modProject, "rwh.yaml")) == "mods:\n  author.rootmod: {path: .}\nprofiles:\n  default: [author.rootmod]\n",
            "a root About/About.xml registers path . and its packageId in the created manifest", "mods: author.rootmod: {path: .}", File.ReadAllText(Path.Combine(modProject, "rwh.yaml")));

        // The packageId from About.xml is validated strictly before it is interpolated into
        // rwh.yaml: a YAML-hostile value refuses creation instead of writing a broken manifest.
        string badProject = Stand.ScenarioAt("badidproject");
        Directory.CreateDirectory(Path.Combine(badProject, "About"));
        File.WriteAllText(Path.Combine(badProject, "About", "About.xml"), "<ModMetaData><packageId>weird: id</packageId></ModMetaData>");
        await Cli.FailIn(badProject, "INVALID_CONFIG", "init", "--game-path", Cli.Install);
        Cli.Check(!File.Exists(Path.Combine(badProject, "rwh.yaml")) && !File.Exists(Path.Combine(badProject, ".rwh", "state", "install.json")) && !Directory.Exists(Path.Combine(badProject, ".rwh", "game")),
            "a hostile About.xml packageId refuses init before the manifest or the game copy are created", "no rwh.yaml, no staged game", badProject);
        // A quirky but strictly valid packageId is registered verbatim and stays plain YAML.
        string oddProject = Stand.ScenarioAt("oddidproject");
        Directory.CreateDirectory(Path.Combine(oddProject, "About"));
        File.WriteAllText(Path.Combine(oddProject, "About", "About.xml"), "<ModMetaData><packageId>author.mod_x-2</packageId></ModMetaData>");
        await Cli.CallIn(oddProject, "init", "--game-path", Cli.Install);
        Cli.Equal("mods:\n  author.mod_x-2: {path: .}\nprofiles:\n  default: [author.mod_x-2]\n", File.ReadAllText(Path.Combine(oddProject, "rwh.yaml")),
            "a valid packageId with '_', digits and '-' is registered verbatim");
    }

    // -------------------------------------------------------------------------------- init: .gitignore consent
    // scenario: init/gitignore
// summary: .gitignore is appended only inside a git repository and only when .rwh is not ignored yet; a tracked .rwh warns
// requires: cli
// timeout: 300
// verifies: s-workspace.storage, m-project.creation
    public static async Task InitGitIgnore()
    {
        bool git;
        try { git = GitOut(Cli.Project, "git", "--version").Code == 0; }
        catch (Exception e) when (e is FileNotFoundException or Win32Exception) { git = false; }
        if (!git) { Cli.Skip("git is not available in PATH"); return; }

        void Reset()
        {
            foreach (string p in new[] { "rwh.yaml", ".gitignore", ".git", ".rwh" })
            {
                string full = Stand.At(p);
                if (!Directory.Exists(full) && !File.Exists(full)) continue;
                // Git marks its object files read-only; on Windows deletion fails without clearing the attribute.
                foreach (var item in Directory.Exists(full) ? new DirectoryInfo(full).EnumerateFileSystemInfos("*", SearchOption.AllDirectories) : [])
                    if (item is FileInfo f && f.IsReadOnly) f.IsReadOnly = false;
                if (Directory.Exists(full)) Directory.Delete(full, true);
                else File.Delete(full);
            }
        }
        string[] Changed(JsonObject r) => r["changed"]!.AsArray().Select(c => (string)c!).ToArray();

        // No repository: the file is never created.
        Reset();
        var noRepo = await Cli.InitStand();
        Cli.Check(!Stand.Exists(".gitignore") && !Changed(noRepo).Contains(".gitignore"),
            "init without a git repository does not touch .gitignore", "no .gitignore, changed without .gitignore", Changed(noRepo));

        // Fresh repository: exactly one appended line, .rwh/ becomes ignored.
        Reset();
        GitOut(Cli.Project, "git", "init", "-q");
        var fresh = await Cli.InitStand();
        Cli.Check(Changed(fresh).Contains(".gitignore"), "init inside a repository reports .gitignore as changed", ".gitignore", Changed(fresh));
        Cli.Equal("\n.rwh/\n", Stand.Text(".gitignore"), "a fresh .gitignore holds exactly one .rwh/ line");
        Cli.Check(GitOut(Cli.Project, "git", "check-ignore", "-q", ".rwh").Code == 0, "git ignores .rwh/ after init", "check-ignore exit 0", Cli.Project);
        Cli.Check(fresh["warnings"] == null, "a clean init emits no warnings", "no warnings", fresh.ToJsonString());

        // Repeat init changes nothing.
        string content = Stand.Text(".gitignore");
        var again = await Cli.InitStand();
        Cli.Check(again["changed"] is JsonArray { Count: 0 } && again["warnings"] == null, "repeat init changes nothing", "changed: [], no warnings", again);
        Cli.Equal(content, Stand.Text(".gitignore"), "repeat init does not touch .gitignore");

        // User lines are preserved verbatim; the entry is appended on a new line.
        Reset();
        GitOut(Cli.Project, "git", "init", "-q");
        Stand.Write(".gitignore", "bin/\nobj/");
        await Cli.InitStand();
        Cli.Equal("bin/\nobj/\n.rwh/\n", Stand.Text(".gitignore"), "init appends on a new line keeping user lines verbatim");

        // A tracked .rwh/ warns and the index stays untouched.
        Reset();
        GitOut(Cli.Project, "git", "init", "-q");
        Directory.CreateDirectory(Stand.At(".rwh"));
        Stand.Write(".rwh/token.txt", "x");
        GitOut(Cli.Project, "git", "add", "-f", ".rwh");
        var tracked = await Cli.InitStand();
        Cli.Equal(".rwh/ is tracked by git. Remove it from the index: git rm -r --cached .rwh",
            (string?)((tracked["warnings"] as JsonArray)?[0]), "init warns when .rwh is already tracked");
        Cli.Check(GitOut(Cli.Project, "git", "ls-files", ".rwh").Stdout.Trim().Length > 0, "init never changes the index", ".rwh still listed by ls-files", Cli.Project);
        var plain = await Cli.Plain("init");
        Cli.Check((plain.Stdout + plain.Stderr).Contains("git rm -r --cached .rwh", StringComparison.Ordinal), "the tracked .rwh warning reaches human output", "! line with git rm -r --cached", plain.Stdout + plain.Stderr);

        // Without git in PATH the consent cannot be checked and .gitignore is left alone.
        Reset();
        GitOut(Cli.Project, "git", "init", "-q");
        var stripped = await InitWithoutGit();
        Cli.Check(stripped["error"] == null && !Changed(stripped).Contains(".gitignore") && !File.Exists(Stand.At(".gitignore")) && stripped["warnings"] == null,
            "init without git in PATH leaves .gitignore untouched with no warnings", "no .gitignore, no warnings", stripped);

        // A parent .gitignore that already ignores .rwh/ is enough.
        Reset();
        string repo = Stand.At("repo"), sub = Stand.At("repo/sub");
        Directory.CreateDirectory(sub);
        GitOut(repo, "git", "init", "-q");
        File.WriteAllText(Path.Combine(repo, ".gitignore"), ".rwh/\n");
        var nested = await Cli.CallIn(sub, "init", "--game-path", Cli.Install);
        Cli.Check(!File.Exists(Path.Combine(sub, ".gitignore")) && !Changed(nested).Contains(".gitignore"),
            "a parent .gitignore that already ignores .rwh/ is left alone", "no project .gitignore", Changed(nested));
        Directory.Delete(repo, true);
    }

    static (int Code, string Stdout) GitOut(string cwd, string file, params string[] args)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = cwd };
        foreach (string a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output);
    }

    // Runs rwh init with a PATH that cannot resolve git; the binary itself is invoked by absolute path.
    static async Task<JsonObject> InitWithoutGit()
    {
        var start = new ProcessStartInfo(Cli.Binary) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Cli.Project };
        foreach (string a in new[] { "init", "--game-path", Cli.Install, "--json" }) start.ArgumentList.Add(a);
        start.EnvironmentVariables["PATH"] = OperatingSystem.IsWindows() ? @"C:\Windows\System32" : "/nonexistent";
        using var p = Process.Start(start)!;
        p.StandardInput.Close();
        string stdout = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        return JsonNode.Parse(stdout.Trim())!.AsObject();
    }

    // -------------------------------------------------------------------------------- init: game source, version and saved choice
    // scenario: init/source
// summary: version validation, saved source vs ENV vs explicit --game-path, no implicit switch
// requires: cli sandbox
// verifies: m-game-installation.choice, m-game-installation.priority, m-game-installation.validate
    public static async Task InitSource()
    {
        string exe = Path.Combine(Cli.Install, Install.Executable);
        string other = Install.Build(exe, Stand.ScenarioAt("install2"));
        string old = Install.Build(exe, Stand.ScenarioAt("install-old"), "1.6.4541");
        string newer = Install.Build(exe, Stand.ScenarioAt("install-newer"), "1.8.2101");

        var mismatch = await Cli.Fail("GAME_VERSION_MISMATCH", "init", "--game-path", old);
        Cli.Check(((string?)mismatch["message"])!.Contains("1.6.4541", StringComparison.Ordinal) && ((string?)mismatch["message"])!.Contains("1.7", StringComparison.Ordinal), "GAME_VERSION_MISMATCH names found and required versions", "Found 1.6.4541, require 1.7+", mismatch);
        Cli.Check(!Stand.Exists(".rwh/game/RimWorld") && !Stand.Exists("rwh.yaml") && !Directory.Exists(Stand.At(".rwh/game/Incoming")), "refused version leaves no installation, manifest or staging", "nothing created", Stand.SnapshotDirectory(Stand.At(".rwh")));
        // A version above the 1.7 minimum is a subsequent compatible version and is accepted.
        await Cli.Call("init", "--game-path", newer);

        string broken = Install.Build(exe, Stand.ScenarioAt("install-broken"));
        File.Delete(Path.Combine(broken, "Assembly-CSharp.dll"));
        var incomplete = await Cli.Fail("GAME_NOT_FOUND", "init", "--game-path", broken);
        Cli.Check(((string?)incomplete["message"])!.Contains("Incomplete RimWorld installation", StringComparison.Ordinal), "GAME_NOT_FOUND explains the incomplete installation", "Incomplete RimWorld installation", incomplete);
        File.Delete(Path.Combine(broken, "Version.txt"));
        await Cli.Fail("GAME_NOT_FOUND", "init", "--game-path", broken);
        var missing = await Cli.Fail("GAME_NOT_FOUND", "init", "--game-path", Stand.ScenarioAt("no-such-dir"));
        Cli.Check(((string?)missing["message"])!.Contains("Unavailable game source", StringComparison.Ordinal), "a missing --game-path is diagnosed, no fallback", "Unavailable game source", missing);
        // The stand's own directory as the game source is recursion (08.04) and must be refused before any copy.
        var recursive = await Cli.Raw(true, "", null, "init", "--game-path", Stand.At(".rwh"));
        Cli.Check((string?)recursive.Json?["error"] is "GAME_NOT_FOUND" or "SOURCE_UNAVAILABLE" && recursive.Code != 0, "init --game-path <project>/.rwh is refused as an invalid or recursive source", "GAME_NOT_FOUND or SOURCE_UNAVAILABLE", recursive);

        // Optional exact prefix: "1.7" accepts 1.7.5041, "1.7.5042" does not.
        Stand.Manifest("game:\n  version: \"1.7\"\nprofiles:\n  default: []\n");
        var ok = await Cli.InitStand();
        Cli.Check((string?)ok["version"] == Install.Version, "game.version prefix 1.7 accepts the stand-in", Install.Version, ok);
        Stand.Manifest("game:\n  version: \"1.7.5042\"\nprofiles:\n  default: []\n");
        await Cli.Fail("GAME_VERSION_MISMATCH", "init", "--game-path", Cli.Install);
        Stand.Manifest("profiles:\n  default: []\n");

        // Saved choice wins over ENV; an unavailable saved source is an error, not a switch.
        string? savedEnv = Environment.GetEnvironmentVariable("RWH_GAME_PATH");
        Environment.SetEnvironmentVariable("RWH_GAME_PATH", other);
        try
        {
            var saved = await Cli.Call("init");
            Cli.Check((string?)saved["source"] == "local" && (string?)Stand.Json(".rwh/state/source.json")["path"] == Cli.Install && saved["changed"] is JsonArray { Count: 0 },
                "repeat init keeps the saved source and ignores a changed RWH_GAME_PATH", "source.json still the first install", saved);
            Directory.Move(Cli.Install, Cli.Install + "-hidden");
            try
            {
                var gone = await Cli.Fail("GAME_NOT_FOUND", "init");
                Cli.Check(Stand.Exists(".rwh/game/RimWorld/Version.txt") && (string?)Stand.Json(".rwh/state/source.json")["path"] == Cli.Install, "unavailable saved source keeps the working installation and the choice", "installation intact", Stand.SnapshotDirectory(Stand.At(".rwh/game")));
            }
            finally { Directory.Move(Cli.Install + "-hidden", Cli.Install); }
            var switched = await Cli.Call("init", "--game-path", other);
            Cli.Check((string?)switched["source"] == "local" && (string?)Stand.Json(".rwh/state/source.json")["path"] == other && switched["changed"]!.AsArray().Any(c => (string?)c == "game"),
                "explicit --game-path switches the source", other, switched);
        }
        finally { Environment.SetEnvironmentVariable("RWH_GAME_PATH", savedEnv); }

        // Without a saved choice the ENV variable is used and stored absolutely.
        string envProject = Stand.ScenarioAt("envproject");
        Directory.CreateDirectory(envProject);
        Environment.SetEnvironmentVariable("RWH_GAME_PATH", other);
        try
        {
            await Cli.CallIn(envProject, "init");
            var stored = JsonNode.Parse(File.ReadAllText(Path.Combine(envProject, ".rwh", "state", "source.json")))!;
            Cli.Check((string?)stored["path"] == other, "RWH_GAME_PATH is used when nothing was saved yet", other, stored.ToJsonString());
        }
        finally { Environment.SetEnvironmentVariable("RWH_GAME_PATH", savedEnv); }

        Cli.Note("local Steam library discovery is not exercised: the host installation is the real multi-GB game");
    }

    // -------------------------------------------------------------------------------- manifest validation
    // scenario: manifest/invalid
// summary: aggregated YAML diagnostics, ranges, --config replacement, status/stop with broken YAML
// requires: cli sandbox
// verifies: m-configuration.validation, m-configuration.schema, m-configuration.limits, m-configuration.replacement, m-commands.control
    public static async Task ManifestInvalid()
    {
        await Cli.InitStand();
        Stand.Manifest("""
            unknownRoot: 1
            game:
              version: 1.x
              branch: "-bad branch"
              dlc: [all, b]
              extra: 1
            mods:
              a.b:
                path: x
                workshop: 5
                version: v1
              c.d:
                github: owner/repo
              e.f:
                github: owner/repo
                version: v1
                sha256: abc
              g.h:
                workshop: 0
              RwhRuntime:
                path: y
              hh.ii:
                github: ../repo
                version: v1
              ii.jj:
                github: owner/repo
                version: ".."
              jj.kk:
                github: owner/repo
                version: "v\x07id"
              bad..id:
                path: .
              "\x07ctl.id":
                path: x
            profiles:
              default: [a.b, a.b, zz.yy]
              other: 3
            hooks:
              beforeRun: 1
            timeouts:
              run: -1
              stop: 0
              exec: 1.5
            runs:
              keep: -5
            """);
        var many = await Cli.Fail("INVALID_CONFIG", "run");
        var details = many["details"]?.AsArray() ?? [];
        Cli.Check(details.Count >= 24, "all detectable errors are collected into details", ">= 24 entries", $"{details.Count}: {string.Join("\n", Details(many))}");
        Cli.Check(details.All(d => d!["code"] != null && d["message"] != null && d["field"] != null), "every detail has field, code and message", "field, code, message", many);
        Detail(many, "root.unknownRoot", "INVALID_CONFIG", "Unknown key");
        Detail(many, "game.version", "INVALID_CONFIG", "components");
        Detail(many, "game.branch", "INVALID_CONFIG", "Invalid Steam branch");
        Detail(many, "game.dlc", "INVALID_CONFIG", "all alone");
        Detail(many, "game.extra", "INVALID_CONFIG", "Unknown key");
        Detail(many, "mods.a.b", "INVALID_CONFIG", "exactly one source");
        Detail(many, "mods.a.b", "INVALID_CONFIG", "require github");
        Detail(many, "mods.c.d", "INVALID_CONFIG", "owner/repo");
        Detail(many, "mods.e.f.sha256", "INVALID_CONFIG", "64 hexadecimal");
        Detail(many, "mods.g.h.workshop", "INVALID_CONFIG", "positive integer");
        Detail(many, "mods.RwhRuntime", "INVALID_CONFIG", "reserved");
        Detail(many, "mods.hh.ii", "INVALID_CONFIG", "owner/repo");
        Detail(many, "mods.ii.jj.version", "INVALID_CONFIG", "tag");
        Detail(many, "mods.jj.kk.version", "INVALID_CONFIG", "tag");
        Detail(many, "mods.bad..id", "INVALID_CONFIG", "packageId");
        Detail(many, "mods.\u0007ctl.id", "INVALID_CONFIG", "packageId");
        Detail(many, "profiles.default", "INVALID_CONFIG", "duplicate mod: a.b", "Undefined or duplicate mod: zz.yy");
        Detail(many, "profiles.other", "INVALID_CONFIG", "Expected a list");
        Detail(many, "hooks.beforeRun", "INVALID_CONFIG", "Expected a list");
        Detail(many, "timeouts.run", "OUT_OF_RANGE", ">= 0");
        Detail(many, "timeouts.stop", "OUT_OF_RANGE", ">= 1");
        Detail(many, "timeouts.exec", "OUT_OF_RANGE");
        Detail(many, "runs.keep", "OUT_OF_RANGE", ">= 0");

        await Cli.Fail("INVALID_CONFIG", "run", "--config", Stand.Write("syntax.yaml", "a: ["));
        await Cli.Fail("INVALID_CONFIG", "run", "--config", Stand.Write("empty.yaml", ""));
        await Cli.Fail("INVALID_CONFIG", "run", "--config", Stand.Write("two.yaml", "profiles:\n  default: []\n---\na: 1\n"));
        await Cli.Fail("INVALID_CONFIG", "run", "--config", Stand.Write("nodefault.yaml", "profiles:\n  testing: []\n"), "--profile", "testing");
        await Cli.Fail("INVALID_CONFIG", "run", "--config", Stand.Write("stop0.yaml", Stand.Yaml(timeouts: "  stop: 0\n")));
        await Cli.Fail("INVALID_CONFIG", "run", "--config", Stand.Write("keepfrac.yaml", Stand.Yaml(runs: "  keep: 1.5\n")));
        await Cli.Fail("INVALID_CONFIG", "init", "--config", Stand.Write("dupkey.yaml", "profiles:\n  default: []\n  default: []\n"));
        await Cli.Fail("INVALID_CONFIG", "init", "--config", Stand.Write("badid.yaml", Stand.Yaml(mods: "  'bad id':\n    path: .\n")));
        // Strict validation keeps arbitrary real tags, prerelease tags and plain branch names
        // working: the manifest parses and --check reports the unprepared sources as skipped
        // without any network access.
        Stand.Manifest(Stand.Yaml(game: "  branch: beta\n",
            mods: "  author.remote:\n    github: Owner-Name/repo.name\n    version: v1.2.3-rc.1\n  other.remote:\n    github: owner2/repo2\n    version: release/2024.01\n"));
        var strict = await Cli.Call("update-mods", "--check", "author.remote", "other.remote");
        Cli.Check(strict["results"] is JsonArray { Count: 2 } && strict["results"]!.AsArray().All(r => (string?)r!["status"] == "skipped"),
            "strict owner/repo, tag and branch rules keep arbitrary real tags and names valid", "two skipped results", strict);
        Stand.Manifest(Stand.Yaml());
        await Cli.Call("init", "--config", Stand.Write("defaults.yaml", Stand.Yaml()), "--game-path", Cli.Install);
        await Cli.Call("init", "--config", Stand.Write("partial.yaml", Stand.Yaml(timeouts: "  run: 0\n  hook: 0\n", runs: "  keep: 0\n", hooks: "  beforeRun: []\n", game: "  dlc: all\n  args: []\n")), "--game-path", Cli.Install);

        // status and stop need no manifest; a broken one stops init, run and reset but not them.
        Stand.Manifest("broken: [");
        var status = await Cli.Call("status");
        Cli.Check((string?)status["state"] == "idle", "status works with an invalid manifest", "idle", status);
        var stop = await Cli.Call("stop");
        Cli.Check((string?)stop["reason"] == "alreadyIdle", "stop works with an invalid manifest", "alreadyIdle", stop);
        await Cli.Fail("INVALID_CONFIG", "init", "--game-path", Cli.Install);
        var resetBroken = await Cli.Call("reset", "--yes");
        Cli.Note($"reset --yes does not read the manifest (spec names only status and stop): {resetBroken.ToJsonString()}");
        await Cli.Fail("RUNTIME_UNAVAILABLE", "exec", "Console.WriteLine(1);");

        // --config replaces the manifest wholesale without moving the root.
        Stand.Manifest(Stand.Yaml());
        string alt = Stand.Write("alt.yaml", Stand.Yaml(extra: "unknownAlt: 1\n"));
        await Cli.Fail("INVALID_CONFIG", "init", "--config", alt);
        await Cli.Fail("INVALID_CONFIG", "run", "--config", alt);
        Stand.Write("alt.yaml", Stand.Yaml(runs: "  keep: 2\n"));
        Directory.CreateDirectory(Stand.At("sub"));
        var inSub = await Cli.CallIn(Stand.At("sub"), "init", "--config", "../alt.yaml", "--game-path", Cli.Install);
        Cli.Check(inSub["changed"] is JsonArray { Count: 0 } && Stand.Text("rwh.yaml") == Stand.Yaml(), "--config path is relative to the invocation directory and rwh.yaml is untouched", "changed: []", inSub);
        var fromSub = await Cli.CallIn(Stand.At("sub"), "status");
        Cli.Check((string?)fromSub["state"] == "idle", "status from a subdirectory uses the project root", "idle", fromSub);
        Cli.Note("defaults run 300 / exec 60 / stop 30 / hook 120 are verified through behaviour in group B (run/ready-timeout, exec/timeout, run/hooks)");
    }

    // -------------------------------------------------------------------------------- selection and reserved arguments before a Run exists
    // scenario: manifest/selection
// summary: profile/mod/argument conflicts refused before any Run exists
// requires: cli sandbox
// verifies: m-mod-resolution.verify-resolution, m-mod-resolution.overrides, m-configuration.overrides
    public static async Task ManifestSelection()
    {
        await Cli.InitStand();
        Stand.LocalMod("author.local", "mods/local");
        Stand.Manifest(Stand.Yaml(mods: "  author.local:\n    path: mods/local\n", profiles: "  default: [author.local]\n  testing: []\n"));
        await Cli.Fail("PROFILE_NOT_FOUND", "run", "--profile", "nope");
        await Cli.Fail("MOD_NOT_FOUND", "run", "--with", "unknown.mod");
        await Cli.Fail("MOD_NOT_FOUND", "run", "--without", "unknown.mod");
        await Cli.Fail("INVALID_ARGUMENT", "run", "--with", "author.local", "--without", "author.local");
        await Cli.Fail("INVALID_ARGUMENT", "run", "--without", "ludeon.rimworld");
        await Cli.Fail("INVALID_ARGUMENT", "run", "--without", "rwh.runtime");
        await Cli.Fail("MOD_NOT_FOUND", "run", "--config", Stand.Write("missing-dlc.yaml", Stand.Yaml(game: "  dlc: [ludeon.rimworld.royalty]\n")));
        await Cli.Fail("MOD_NOT_FOUND", "run", "--config", Stand.Write("gone.yaml", Stand.Yaml(mods: "  author.gone:\n    path: mods/gone\n", profiles: "  default: [author.gone]\n")));
        await Cli.Fail("INVALID_ARGUMENT", "run", "--", "-Headless", "-NoWindow");
        await Cli.Fail("INVALID_ARGUMENT", "run", "--", "-mod=X");
        await Cli.Fail("INVALID_ARGUMENT", "run", "--", "-savedatafolder=X");
        await Cli.Fail("INVALID_ARGUMENT", "run", "--", "-NoFileLog");
        await Cli.Fail("INVALID_ARGUMENT", "run", "--config", Stand.Write("headless.yaml", Stand.Yaml(game: "  args: [-Headless]\n")), "--", "-NoWindow");
        await Cli.Fail("INVALID_CONFIG", "run", "--profile", "testing", "--config", Stand.Write("nodefault2.yaml", "profiles:\n  testing: []\n"));
        Cli.Check(!File.Exists(Stand.State) && !Directory.Exists(Stand.At(".rwh/runs")), "every refusal above happens before a Run is allocated", "no run.json, no runs/", Stand.SnapshotDirectory(Stand.At(".rwh")));
    }

    // -------------------------------------------------------------------------------- reset / clean confirmation
    static JsonObject BusySnapshot(long run) => new()
    {
        ["schema"] = 1, ["run"] = run, ["state"] = "running", ["startedAt"] = "2026-12-22T00:00:00Z",
        ["group"] = "0123456789abcdef0123456789abcdef", ["gamePipe"] = "", ["owner"] = 0, ["intent"] = true,
        ["afterIndex"] = 0, ["hookResults"] = new JsonArray(), ["ready"] = true, ["args"] = new JsonArray(), ["expectedMods"] = new JsonArray(),
        ["errors"] = new JsonArray(), ["warnings"] = new JsonArray(),
        ["manifest"] = new JsonObject { ["game"] = new JsonObject { ["branch"] = "public" }, ["mods"] = new JsonObject(), ["profiles"] = new JsonObject(),
            ["hooks"] = new JsonObject(), ["timeouts"] = new JsonObject { ["run"] = 300, ["exec"] = 60, ["stop"] = 30, ["hook"] = 120 }, ["keep"] = 5 },
        ["selection"] = new JsonObject { ["profile"] = "default", ["with"] = new JsonArray(), ["without"] = new JsonArray() }
    };

    // scenario: maintenance/confirm
// summary: reset/clean confirmation, targets, busy stand STAND_BUSY, what is kept or removed
// requires: cli sandbox
// verifies: m-commands.noninteractive, s-workspace.maintenance, s-workspace.preservation
    public static async Task MaintenanceConfirm()
    {
        await Cli.InitStand();
        string manifest = Stand.Text("rwh.yaml");
        Stand.Write(".rwh/game/AppData/Temp/keep.txt", "temp");
        Stand.Write(".rwh/game/AppData/Config/user.xml", "<x/>");
        Stand.Write(".rwh/game/RimWorld/Mods/usermod/About/About.xml", "<ModMetaData><packageId>user.mod</packageId></ModMetaData>");
        Stand.Write(".rwh/runs/0001/logs/rwh.log", "history");
        Stand.Write(".rwh/mods/dep/About/About.xml", "<ModMetaData><packageId>dep.mod</packageId></ModMetaData>");
        Stand.Write(".agents/skills/other/SKILL.md", "other skill\n");
        Stand.Write("notes.txt", "keep");
        string before = Stand.SnapshotDirectory(Stand.Project);

        // Without --yes: list targets, warn, exit 1, change nothing, never prompt.
        foreach (string command in new[] { "reset", "clean" })
        {
            string[] targets = command == "reset" ? [".rwh/game/AppData/", ".rwh/game/RimWorld/Mods/"] : [".rwh/", ".agents/skills/rwh/"];
            foreach (string stdin in new[] { "", "y\n" })
            {
                var refused = await Cli.FailStdin(stdin, "CONFIRMATION_REQUIRED", command);
                Cli.Equal(string.Join(",", targets), string.Join(",", refused["targets"]!.AsArray().Select(t => (string?)t)), $"{command} without --yes lists its targets");
                Cli.Check(((string?)refused["message"])!.Contains("saved games", StringComparison.Ordinal) && ((string?)refused["message"])!.Contains("--yes", StringComparison.Ordinal), $"{command} warns about saved games and --yes", refused["message"], refused);
            }
            var plain = await Cli.Plain(command);
            Cli.Check(plain.Code == 1 && plain.Stdout.Contains("targets:", StringComparison.Ordinal) && plain.Stderr.Contains("CONFIRMATION_REQUIRED", StringComparison.Ordinal) && plain.Stderr.Contains("saved games", StringComparison.Ordinal),
                $"plain {command} without --yes prints the code and warning on stderr and the targets", "exit 1, stderr CONFIRMATION_REQUIRED", plain);
        }
        Cli.Equal(before, Stand.SnapshotDirectory(Stand.Project), "refused reset and clean leave every file unchanged");

        // reset --yes recreates AppData and standard Mods, keeps everything else.
        var reset = await Cli.Call("reset", "--yes");
        Cli.Equal(".rwh/game/AppData/,.rwh/game/RimWorld/Mods/", string.Join(",", reset["reset"]!.AsArray().Select(t => (string?)t)), "reset lists the recreated resources");
        Cli.Equal("[\"reset deletes saved games.\"]", reset["warnings"]!.ToJsonString(), "reset warns about saved games");
        Cli.Check(!Stand.Exists(".rwh/game/AppData/Temp/keep.txt") && !Stand.Exists(".rwh/game/AppData/Config/user.xml") && Directory.Exists(Stand.At(".rwh/game/AppData/Temp")), "reset removes AppData content and recreates Temp");
        Cli.Check(!Directory.Exists(Stand.At(".rwh/game/RimWorld/Mods/usermod")) && Directory.Exists(Stand.At(".rwh/game/RimWorld/Mods")), "reset restores the standard Mods");
        Cli.Check(Stand.Exists(".rwh/game/RimWorld/Version.txt") && Stand.Exists(".rwh/runs/0001/logs/rwh.log") && Stand.Exists(".rwh/mods/dep/About/About.xml") &&
            Stand.Exists(".rwh/state/source.json") && Stand.Exists(".rwh/state/mods.json") && Stand.Exists(".agents/skills/rwh/SKILL.md") && Stand.Exists("notes.txt"), "reset keeps installation, history, dependencies, choice, index and Skill");
        Cli.Check(File.ReadAllText(Stand.At(".agents/skills/other/SKILL.md")) == "other skill\n" && Stand.Text("rwh.yaml") == manifest, "reset keeps other Skills and the manifest");

        // clean --yes removes .rwh and the RWH Skill only.
        var clean = await Cli.Call("clean", "--yes");
        Cli.Equal(".rwh/,.agents/skills/rwh/", string.Join(",", clean["removed"]!.AsArray().Select(t => (string?)t)), "clean lists the removed resources");
        Cli.Check(!Directory.Exists(Stand.At(".rwh")) && !Directory.Exists(Stand.At(".agents/skills/rwh")), "clean removes .rwh and the RWH Skill");
        Cli.Check(Stand.Exists(".agents/skills/other/SKILL.md") && Stand.Exists("notes.txt") && Stand.Exists("rwh.yaml") && Directory.Exists(Stand.ScenarioAt("install")), "clean keeps the manifest, other Skills, user files and the original installation");
        var idle = await Cli.Call("status");
        Cli.Check((string?)idle["state"] == "idle" && idle["run"] == null, "status after clean is idle", "idle", idle);

        // Busy stand: checked before confirmation; --yes does not bypass it.
        await Cli.InitStand();
        Stand.Write(".rwh/state/run.json", BusySnapshot(7).ToJsonString());
        using (var held = new FileStream(Stand.At(".rwh/state/run.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            foreach (string[] command in new[] { new[] { "reset", "--yes" }, new[] { "clean", "--yes" }, new[] { "reset" }, new[] { "clean" }, new[] { "run" }, new[] { "init", "--game-path", Cli.Install }, new[] { "update-mods" } })
            {
                var busy = await Cli.Fail("STAND_BUSY", command);
                Cli.Equal("7", busy["activeRun"]?.ToString(), $"{string.Join(' ', command)} on a busy stand reports activeRun");
            }
            var check = await Cli.Call("update-mods", "--check");
            Cli.Check(check["results"] is JsonArray { Count: 0 }, "update-mods --check stays available on a busy stand", "results: []", check);
        }
        Cli.Check(Stand.Exists(".rwh/state/source.json") && Stand.Text(".rwh/state/run.json") == BusySnapshot(7).ToJsonString(), "busy refusals changed nothing");

        // A leftover run.lock that nobody holds does not mean busy.
        Cli.Check(File.Exists(Stand.At(".rwh/state/run.lock")), "run.lock file remains after the holder closed it");
        File.Delete(Stand.State);
        var free = await Cli.Call("status");
        Cli.Check((string?)free["state"] == "idle", "leftover lock without a Run snapshot reads as idle", "idle", free);
        var resetFree = await Cli.Call("reset", "--yes");
        Cli.Check(resetFree["reset"] != null, "reset works once the lock is released and the stand idle", resetFree["reset"], resetFree);

        // B13: a Run that ended without removing its Unix socket directory is cleaned by clean.
        if (!OperatingSystem.IsWindows())
        {
            var finished = BusySnapshot(9);
            finished["state"] = "finished";
            string group = (string)finished["group"]!;
            string pipeDir = "/tmp/rwh-" + group;
            Directory.CreateDirectory(pipeDir);
            File.WriteAllText(Path.Combine(pipeDir, "host"), "");
            Stand.Write(".rwh/state/run.json", finished.ToJsonString());
            var cleaned = await Cli.Call("clean", "--yes");
            Cli.Check(!Directory.Exists(pipeDir), "clean removes the socket directory /tmp/rwh-<group> of the last Run (B13)",
                "absent", Stand.SnapshotDirectory(pipeDir));
            Cli.Check(!Stand.Exists(".rwh") && cleaned["removed"]!.AsArray().Any(t => (string?)t == ".rwh/"),
                "clean still removes .rwh and reports the removed resources", ".rwh/", cleaned);
        }
        else Cli.Note("Unix socket directory cleanup by clean is verified on Linux only");
    }

    // -------------------------------------------------------------------------------- run.json snapshot integrity
    // scenario: state/corrupt-snapshot
// summary: corrupt run.json is IO_ERROR, never idle; interrupted writes
// requires: cli sandbox
// verifies: m-run-state.snapshot, m-run-state.atomic
    public static async Task StateSnapshot()
    {
        await Cli.InitStand();
        var idle = await Cli.Raw(true, "", null, "status");
        Cli.Check(idle.Code == 0, "status before any Run succeeds", idle);

        // A complete snapshot that lost schema or group is corrupt (m-run-state.snapshot), never busy.
        foreach (string missing in new[] { "schema", "group" })
        {
            var incomplete = BusySnapshot(1);
            incomplete.Remove(missing);
            File.WriteAllText(Stand.State, incomplete.ToJsonString());
            var status = await Cli.Fail("IO_ERROR", "status");
            Cli.Check(((string?)status["message"])!.Contains("snapshot", StringComparison.OrdinalIgnoreCase),
                $"run.json without {missing} is rejected as IO_ERROR", "IO_ERROR about the snapshot", status);
            await Cli.Fail("IO_ERROR", "stop");
            await Cli.Fail("IO_ERROR", "run");
        }
        File.Delete(Stand.State);
        var restored = await Cli.Call("status");
        Cli.Check((string?)restored["state"] == "idle", "removing a snapshot without schema/group restores idle", "idle", restored);

        // A leftover temporary sibling never counts as the snapshot.
        Stand.Write(".rwh/state/run.json.new", "{ \"schema\": 1, \"run\": 3, \"state\": \"runni");
        var stillIdle = await Cli.Call("status");
        Cli.Check((string?)stillIdle["state"] == "idle", "an interrupted write (run.json.new only) does not create a Run", "idle", stillIdle);

        foreach (string corrupt in new[] { "{ not json", "null", "[]", """{"schema":2,"run":1,"state":"running"}""", """{"schema":1,"run":0,"state":"running"}""",
                     """{"schema":1,"run":1,"state":"bogus"}""", """{"schema":1,"run":1,"state":"running","group":"xyz"}""" })
        {
            File.WriteAllText(Stand.State, corrupt);
            var status = await Cli.Fail("IO_ERROR", "status");
            Cli.Check(((string?)status["message"])!.Contains("state", StringComparison.OrdinalIgnoreCase) || ((string?)status["message"])!.Contains("snapshot", StringComparison.OrdinalIgnoreCase), $"corrupt snapshot {corrupt} is reported as IO_ERROR, never as idle", "IO_ERROR about the snapshot", status);
            await Cli.Fail("IO_ERROR", "stop");
            await Cli.Fail("IO_ERROR", "reset", "--yes");
            var run = await Cli.Fail("IO_ERROR", "run");
            Cli.Check(run["run"] == null, "a corrupt snapshot yields no Run number", "run null", run);
        }
        File.Delete(Stand.State);
        var back = await Cli.Call("status");
        Cli.Check((string?)back["state"] == "idle" && back["run"] == null, "removing the corrupt snapshot restores idle", "idle", back);
    }

    // -------------------------------------------------------------------------------- status / stop / exec without any Run
    // scenario: status/idle
// summary: status/stop/exec/update-mods without any Run
// requires: cli sandbox
// verifies: m-output.status, m-output.stop, m-output.maintenance, m-commands.control
    public static async Task StatusIdle()
    {
        await Cli.InitStand();
        var status = await Cli.Call("status");
        foreach (var (field, expected) in new[] { ("run", "null"), ("state", "\"idle\""), ("busy", "false"), ("ready", "false"), ("startedAt", "null"), ("exitCode", "null"), ("log", "null"), ("responsive", "null"), ("execState", "null") })
            Cli.Equal(expected, status[field]?.ToJsonString() ?? "null", $"idle status {field}");
        Cli.Check(!status.ContainsKey("runError") && !status.ContainsKey("warnings"), "idle status has no runError or warnings", status);
        Cli.Check(status.ContainsKey("exitCode") && status.ContainsKey("execState") && status.ContainsKey("responsive"), "execState, responsive and exitCode are present as null (07.20)", status);

        var stop = await Cli.Call("stop");
        foreach (var (field, expected) in new[] { ("run", "null"), ("state", "\"idle\""), ("reason", "\"alreadyIdle\""), ("forced", "false"), ("exitCode", "null"), ("log", "null") })
            Cli.Equal(expected, stop[field]?.ToJsonString() ?? "null", $"stop on a free stand: {field}");
        Cli.Check(!Directory.Exists(Stand.At(".rwh/runs")) && !File.Exists(Stand.State), "stop on a free stand creates no Run", "no runs/, no run.json", Stand.SnapshotDirectory(Stand.At(".rwh")));

        await Cli.Fail("RUNTIME_UNAVAILABLE", "exec", "Console.WriteLine(1);");
        await Cli.Fail("RUNTIME_UNAVAILABLE", "exec", "--file", Stand.Write("x.csx", "Console.WriteLine(1);"));

        var update = await Cli.Call("update-mods");
        Cli.Check(update["results"] is JsonArray { Count: 0 }, "update-mods without remote sources returns empty results", "results: []", update);
        var check = await Cli.Call("update-mods", "--check");
        Cli.Check(check["results"] is JsonArray { Count: 0 }, "update-mods --check without remote sources returns empty results", check);
        var partial = await Cli.Fail("UPDATE_FAILED", "update-mods", "nobody.unknown");
        var entry = partial["results"]![0]!;
        Cli.Check((string?)entry["packageId"] == "nobody.unknown" && (string?)entry["status"] == "failed" && (string?)entry["error"] == "MOD_NOT_FOUND", "unknown packageId is a failed result kept in results", "failed/MOD_NOT_FOUND", partial);
    }

    // -------------------------------------------------------------------------------- exec argument validation
    // scenario: exec/arguments
    // summary: exec source and --timeout validation
    // requires: cli sandbox
    // verifies: m-commands.exec, m-configuration.limits, m-script-sources.paths
    public static async Task ExecArguments()
    {
        await Cli.InitStand();
        await Cli.Fail("INVALID_ARGUMENT", "exec", "Console.WriteLine(1);", "Console.WriteLine(2);");
        await Cli.Fail("INVALID_ARGUMENT", "exec", "--file", "a.csx", "Console.WriteLine(1);");
        await Cli.Fail("INVALID_ARGUMENT", "exec", "--timeout");
        await Cli.Fail("INVALID_ARGUMENT", "exec", "--timeout", "-5", "Console.WriteLine(1);");
        await Cli.Fail("INVALID_ARGUMENT", "exec", "--timeout", "60.0", "Console.WriteLine(1);");
        await Cli.Fail("INVALID_ARGUMENT", "exec", "--file");
        await Cli.Fail("INVALID_ARGUMENT", "exec", "--file", "a.csx", "--file", "b.csx");
        await Cli.Fail("INVALID_ARGUMENT", "--timeout", "1", "exec", "x");
        // Valid syntax but no live game: the source is not even read.
        await Cli.Fail("RUNTIME_UNAVAILABLE", "exec", "--timeout", "0", "Console.WriteLine(1);");
        await Cli.Fail("RUNTIME_UNAVAILABLE", "exec", "--file", "does-not-exist.csx");
        await Cli.Fail("RUNTIME_UNAVAILABLE", "exec", "#r \"System\"");
        await Cli.Fail("RUNTIME_UNAVAILABLE", "exec", "#load \"missing.csx\"");

        // 07 synopsis / m-commands.exec: no CODE, no --file and a terminal (non-redirected) stdin
        // is a syntax error before Locate/Current, so it also holds outside any project.
        string nop = Stand.ScenarioAt("no-project-tty");
        Directory.CreateDirectory(nop);
        try
        {
            var tty = await Cli.Tty(nop, "--json", "exec");
            Cli.Check(tty.Code == 2 && (string?)tty.Json?["error"] == "INVALID_ARGUMENT",
                "exec without CODE/--file and without redirected stdin fails immediately with INVALID_ARGUMENT (exit 2)",
                "INVALID_ARGUMENT, exit 2", tty);
            Cli.Check(((string?)tty.Json?["message"] ?? "").Contains("stdin", StringComparison.OrdinalIgnoreCase),
                "the refusal explains that CODE, --file or redirected stdin is required", "message mentions stdin", tty.Json?["message"]);
            Cli.Check(!File.Exists(Path.Combine(nop, "rwh.yaml")) && !Directory.Exists(Path.Combine(nop, ".rwh")),
                "the refused exec did not locate or create a project (A3: before Locate/Current)",
                "no rwh.yaml, no .rwh", Stand.SnapshotDirectory(Path.Combine(nop, ".rwh")));
        }
        catch (NotSupportedException)
        {
            Cli.Note("exec without a source and without redirected stdin needs a terminal; this host has no /usr/bin/script and the runner's stdin is redirected");
        }
    }
}
