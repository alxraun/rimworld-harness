// parents: @.frostline/graph/s-supervisor.xml, @.frostline/graph/s-sandbox.xml, @.frostline/graph/s-protocol.xml, @.frostline/graph/m-run-lifecycle.xml, @.frostline/graph/m-recovery.xml, @.frostline/graph/m-hooks.xml, @.frostline/graph/m-run-history.xml, @.frostline/graph/m-runtime-client.xml, @.frostline/graph/m-script-sources.xml
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace E2E;

// Group B: Runs with the fixture process inside the product sandbox. If the host
// cannot provide the sandbox the product answers SANDBOX_UNAVAILABLE and the
// scenario is reported as blocked — never as passed.
public static partial class Scenarios
{
    static string Core => "ludeon.rimworld";
    static string Runtime => "rwh.runtime";
    static string[] GameArgs => Stand.Headless ? ["-savedatafolder=../AppData", "-Headless"] : ["-savedatafolder=../AppData"];

    static void EqualMods(string[] expected, JsonNode? actual, string description) =>
        Cli.Equal(string.Join(",", expected), string.Join(",", actual?.AsArray().Select(x => (string?)x) ?? []), description);

    static JsonObject RunError(JsonObject response) => response["runError"]!.AsObject();
    static string Snapshot(string path) => File.Exists(path) ? File.ReadAllText(path) : "(absent)";

    static async Task StopFinished()
    {
        var stop = await Cli.Call("stop");
        Cli.Check((string?)stop["state"] is "finished" or "failed", "stand is free after stop", "finished or failed", stop);
    }

    // Waits until the Run is no longer busy (game exited by itself).
    static async Task<JsonObject> WaitFinished(int timeoutMs = 20000)
    {
        JsonObject last = new();
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            last = await Cli.Call("status");
            if (last["busy"]?.GetValue<bool>() != true) return last;
            await Task.Delay(150);
        }
        Cli.Require(false, "Run finishes by itself", "busy false", last);
        return last;
    }

    // ------------------------------------------------------------------ lifecycle
    public static async Task RunLifecycle()
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml());
        var run = await Cli.Call("run", "--", "delay=0");
        Cli.Equal("1", run["run"]?.ToString(), "first Run is numbered 1");
        Cli.Equal("running", (string?)run["state"], "run returns on readiness with state running");
        Cli.Equal("true", run["ready"]?.ToJsonString(), "run reports ready");
        Cli.Equal(".rwh/runs/0001/logs/Player.log", (string?)run["log"], "run points at this Run's Player.log");
        Cli.Check(run["exitCode"] == null && Stand.Text(".rwh/runs/0001/logs/Player.log").Contains("Fixture started", StringComparison.Ordinal), "live Player.log of the Run exists; no exitCode while busy", run);

        var snapshot = Stand.Run()!;
        Cli.Check(snapshot["owner"]!.GetValue<int>() > 0 && snapshot["game"]!["pid"]!.GetValue<int>() > 0 && snapshot["launched"] != null && snapshot["intent"]!.GetValue<bool>(),
            "run.json records owner, game identity, launch time and intent", snapshot);
        EqualMods([Core, Runtime], snapshot["expectedMods"], "expectedMods are Core and RWH Runtime");
        var modsConfig = System.Xml.Linq.XDocument.Load(Stand.At(".rwh/game/AppData/Config/ModsConfig.xml")).Root!;
        EqualMods([Core, Runtime], Stand.Node(modsConfig.Element("activeMods")!.Elements().Select(x => x.Value).ToArray()), "ModsConfig.xml carries the expected order");

        var args = Stand.Args();
        Cli.Equal(string.Join("|", GameArgs) + "|delay=0", string.Join("|", args["args"]!.AsArray().Select(a => (string?)a)), "game receives -savedatafolder=../AppData first, then the literal arguments");
        string[] env = args["env"]!.AsArray().Select(e => (string)e!).ToArray();
        string[] platformEnv = OperatingSystem.IsWindows()
            ? ["RWH_PIPE", "RWH_TOKEN", "RWH_RUN", "RWH_DIRECTORY", "USERPROFILE", "TEMP", "TMP", "PATH", "SystemRoot", "COMSPEC"]
            : ["RWH_PIPE", "RWH_TOKEN", "RWH_RUN", "RWH_DIRECTORY", "HOME", "TMPDIR", "PATH"];
        Cli.Check(platformEnv.All(env.Contains), "game environment carries the protocol and platform variables", string.Join(",", platformEnv), env);
        Cli.Check(!env.Contains("RWH_STEAM_CONFIG_BASE64") && !env.Contains("RWH_STEAM_CONFIG_FILE") && !env.Contains("RWH_TEST_MARKER"), "host variables are not passed to the game", env);
        Cli.Check(snapshot["game"]!["pid"]!.GetValue<int>() > 0 && args["pid"]!.GetValue<int>() > 0, "args.json and run.json record process ids", "both > 0", $"{args["pid"]} / {snapshot["game"]!["pid"]}");
        Cli.Note($"recorded game identity pid {snapshot["game"]!["pid"]} path {snapshot["game"]!["path"]}; fixture pid {args["pid"]}" +
            (OperatingSystem.IsWindows() ? " (AppContainer/Job)" : " (bwrap with --unshare-pid forks the game)"));

        var status = await Cli.Call("status");
        foreach (var (field, expected) in new[] { ("run", "1"), ("state", "\"running\""), ("busy", "true"), ("ready", "true"), ("responsive", "true"), ("execState", "\"idle\""), ("exitCode", "null"), ("log", "\".rwh/runs/0001/logs/Player.log\"") })
            Cli.Equal(expected, status[field]?.ToJsonString(), $"status during the Run: {field}");
        var started = DateTimeOffset.Parse((string)status["startedAt"]!);
        Cli.Check(started.Offset == TimeSpan.Zero && ((string)status["startedAt"]!).EndsWith('Z'), "startedAt is UTC RFC 3339", "…Z", status["startedAt"]);
        Cli.Check(!status.ContainsKey("runError"), "a healthy Run has no runError", status);
        var sub = await Cli.CallIn(Stand.At(".rwh/runs"), "status");
        Cli.Equal("1", sub["run"]?.ToString(), "status from a subdirectory resolves the same project");
        Cli.Check(Stand.Exists(".rwh/game/RimWorld/Mods/RWHRuntime/About/About.xml") && Stand.Text(".rwh/game/RimWorld/Mods/RWHRuntime/About/About.xml").Contains("rwh.runtime", StringComparison.Ordinal), "RWH Runtime is synchronized into working Mods");
        Cli.Equal("0001", Stand.LatestTarget(), ".rwh/runs/latest points at the accepted Run");

        var stop = await Cli.Call("stop");
        foreach (var (field, expected) in new[] { ("run", "1"), ("state", "\"finished\""), ("reason", "\"stopped\""), ("forced", "false"), ("exitCode", "0"), ("log", "\".rwh/runs/0001/logs/Player.log\"") })
            Cli.Equal(expected, stop[field]?.ToJsonString(), $"stop result: {field}");
        Cli.Check(!stop.ContainsKey("runError") && Stand.Text(".rwh/runs/0001/logs/Player.log").Contains("Fixture stopped", StringComparison.Ordinal), "stop finalizes cleanly and the game wrote its whole log", stop);

        var after = await Cli.Call("status");
        foreach (var (field, expected) in new[] { ("state", "\"finished\""), ("busy", "false"), ("ready", "true"), ("responsive", "null"), ("execState", "null"), ("exitCode", "0") })
            Cli.Equal(expected, after[field]?.ToJsonString(), $"status after the Run: {field}");
        string rwhLog = Stand.RwhLog();
        Cli.Check(rwhLog.Contains("Accepted", StringComparison.Ordinal) && rwhLog.Contains("Ready", StringComparison.Ordinal) && rwhLog.Contains("Finalized stopped exitCode=0", StringComparison.Ordinal), "rwh.log records acceptance, readiness and finalization", rwhLog);
        Cli.Check(Directory.GetFiles(Stand.At(".rwh/state"), "*.keys").Length == 0, "Run credentials are removed after finalization");
        Cli.Check(File.Exists(Stand.At(".rwh/state/run.lock")), "run.lock file persists unlocked");
        var again = await Cli.Call("stop");
        Cli.Equal("\"alreadyIdle\"", again["reason"]?.ToJsonString(), "stop on a free stand reports alreadyIdle");
    }

    // ------------------------------------------------------------------ readiness timeout
    public static async Task RunReadyTimeout()
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml(timeouts: "  run: 2\n"));
        var sw = Stopwatch.StartNew();
        var run = await Cli.Fail("RUN_TIMEOUT", "run", "--", "delay=4000");
        sw.Stop();
        Cli.Check(sw.ElapsedMilliseconds is >= 1900 and <= 6000, "RUN_TIMEOUT is reported at timeouts.run after the process started", "2–6 s", $"{sw.ElapsedMilliseconds} ms");
        Cli.Equal("1", run["run"]?.ToString(), "the timed-out Run keeps its number");
        Cli.Equal("starting", (string?)run["state"], "Run is still starting when the client gives up");
        Cli.Equal("false", run["ready"]?.ToJsonString(), "Run is not ready at timeout");
        Cli.Check(((string?)run["message"])!.Contains("background", StringComparison.OrdinalIgnoreCase), "RUN_TIMEOUT says the launch continues in background", run["message"], run);
        Cli.Check(run["log"] != null && File.Exists(Stand.At((string)run["log"]!)), "RUN_TIMEOUT includes the Run log path", run["log"], run);
        var status = await Cli.Call("status");
        Cli.Equal("true", status["busy"]?.ToJsonString(), "status after RUN_TIMEOUT is still busy");
        Cli.Equal("false", status["ready"]?.ToJsonString(), "status after RUN_TIMEOUT is not yet ready");
        Cli.Check(Stand.RwhLog().Contains("RUN_TIMEOUT", StringComparison.Ordinal), "rwh.log records RUN_TIMEOUT", Stand.RwhLog());
        var ready = await Stand.WaitReady(10000);
        Cli.Equal("running", (string?)ready["state"], "later status confirms readiness");
        await StopFinished();
    }

    // ------------------------------------------------------------------ exit before readiness, exit code after readiness
    public static async Task RunEarlyExit()
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml(hooks: "  afterStop:\n    - " + Stand.ShellAppend(Stand.ScenarioAt("after.txt"), "after") + "\n"));
        var zero = await Cli.Fail("GAME_EXITED_BEFORE_READY", "run", "--", "early", "exit=0");
        Cli.Equal("0", zero["exitCode"]?.ToJsonString(), "early exit with code 0 reports exitCode 0");
        Cli.Equal("failed", (string?)zero["state"], "exit before readiness fails the Run");
        var status = await Cli.Call("status");
        Cli.Equal("0", status["exitCode"]?.ToJsonString(), "status keeps exitCode 0 of the failed Run");
        Cli.Equal("GAME_EXITED_BEFORE_READY", (string?)RunError(status)["code"], "status runError is GAME_EXITED_BEFORE_READY");
        Cli.Equal("false", status["ready"]?.ToJsonString(), "ready stays false");
        Cli.Check(File.Exists(Stand.ScenarioAt("after.txt")), "afterStop runs after any exit of a started game");
        // A game that exits a moment after start: either GAME_EXITED_BEFORE_READY or (if readiness won
        // the race) finished — but never a spurious GAME_START_FAILED from identity capture.
        var fast = await Cli.Raw(true, "", null, "run", "--", "selfexit=100", "exit=0");
        var fastStatus = await WaitFinished();
        Cli.Check(Stand.Errors(fastStatus).All(e => e == "GAME_EXITED_BEFORE_READY") && (fast.Code != 0) == ((string?)fast.Json?["error"] == "GAME_EXITED_BEFORE_READY"),
            "fast exit after start records only GAME_EXITED_BEFORE_READY (no GAME_START_FAILED race)", "GAME_EXITED_BEFORE_READY or finished", fastStatus["runError"] ?? fastStatus["state"]);
        var nonzero = await Cli.Fail("GAME_EXITED_BEFORE_READY", "run", "--", "early", "exit=3");
        Cli.Equal("3", nonzero["exitCode"]?.ToJsonString(), "early exit with code 3 reports exitCode 3");
        Cli.Equal("3", nonzero["run"]?.ToString(), "next Run gets the next number");
    }

    public static async Task RunExitCode()
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml());
        var run = await Cli.Call("run", "--", "selfexit=300", "exit=1");
        Cli.Equal("true", run["ready"]?.ToJsonString(), "Run becomes ready");
        var status = await WaitFinished();
        Cli.Equal("finished", (string?)status["state"], "nonzero game exit after readiness with clean hooks is finished");
        Cli.Equal("1", status["exitCode"]?.ToJsonString(), "exitCode reports the game's code");
        Cli.Check(!status.ContainsKey("runError"), "no runError for a plain nonzero exit", status);
        var stop = await Cli.Call("stop");
        Cli.Equal("\"alreadyIdle\"", stop["reason"]?.ToJsonString(), "stop after a finished Run is alreadyIdle");
    }

    // ------------------------------------------------------------------ hooks decide the technical result
    public static async Task RunAfterStopError()
    {
        await Cli.InitFixture();
        string second = Stand.ScenarioAt("second.txt");
        Stand.Manifest(Stand.Yaml(hooks: $"  afterStop:\n    - {Stand.ShellExit(1)}\n    - {Stand.ShellWrite(second, "second")}\n"));
        var run = await Cli.Call("run", "--", "selfexit=200", "exit=0");
        Cli.Equal("true", run["ready"]?.ToJsonString(), "Run becomes ready");
        var status = await WaitFinished();
        Cli.Equal("failed", (string?)status["state"], "an afterStop error fails the Run");
        Cli.Equal("0", status["exitCode"]?.ToJsonString(), "exitCode stays the game's 0 (07.02)");
        Cli.Equal("0", (await Cli.Raw(true, "", null, "status")).Code.ToString(), "status of a failed Run still exits 0");
        var error = RunError(status);
        Cli.Equal("HOOK_FAILED", (string?)error["code"], "runError is HOOK_FAILED");
        Cli.Check(((string?)error["message"])!.Contains("afterStop[0]", StringComparison.Ordinal) && ((string?)error["message"])!.Contains("code 1", StringComparison.Ordinal), "runError names the hook and its code", error);
        Cli.Check(File.Exists(second) && Stand.RwhLog().Contains("afterStop[0] exit=1", StringComparison.Ordinal) && Stand.RwhLog().Contains("afterStop[1] exit=0", StringComparison.Ordinal), "every afterStop runs and rwh.log records each exit code", Stand.RwhLog());
    }

    // ------------------------------------------------------------------ competing runs
    public static async Task RunCompeting()
    {
        await Cli.InitFixture();
        string counter = Stand.ScenarioAt("before.txt");
        Stand.Manifest(Stand.Yaml(hooks: $"  beforeRun:\n    - {Stand.ShellAppend(counter, "before")}\n"));
        var first = await Cli.Background("run", "--", "delay=2500");
        var second = await Cli.Background("run", "--", "delay=2500");
        var results = new[] { await first.Result(), await second.Result() };
        var winner = results.Single(r => r.Code == 0);
        var loser = results.Single(r => r.Code != 0);
        var win = winner.Json ?? JsonNode.Parse(winner.Stdout.Trim())!.AsObject();
        var lose = loser.Json ?? JsonNode.Parse(loser.Stdout.Trim())!.AsObject();
        Cli.Equal("1", win["run"]?.ToString(), "exactly one run is accepted as Run 1");
        Cli.Equal("true", win["ready"]?.ToJsonString(), "the accepted run reaches readiness");
        Cli.Equal("STAND_BUSY", (string?)lose["error"], "the competing run is refused with STAND_BUSY");
        Cli.Equal("1", lose["activeRun"]?.ToString(), "STAND_BUSY reports activeRun");
        Cli.Equal("1", File.ReadAllLines(counter).Length.ToString(), "beforeRun ran exactly once");
        Cli.Equal("1", (Stand.RwhLog().Split("Accepted").Length - 1).ToString(), "rwh.log has one acceptance");
        Cli.Equal("1", Stand.RunNumbers().Length.ToString(), "only one Run directory exists");
        await Stand.WaitReady();
        await StopFinished();
    }

    // ------------------------------------------------------------------ beforeRun failure
    public static async Task RunBeforeRunError()
    {
        await Cli.InitFixture();
        string second = Stand.ScenarioAt("second.txt"), after = Stand.ScenarioAt("after.txt");
        Stand.Manifest(Stand.Yaml(hooks: $"  beforeRun:\n    - {Stand.ShellExit(3)}\n    - {Stand.ShellWrite(second, "second")}\n  afterStop:\n    - {Stand.ShellWrite(after, "after")}\n"));
        var run = await Cli.Fail("HOOK_FAILED", "run");
        Cli.Equal("1", run["run"]?.ToString(), "the failed preparation is Run 1");
        Cli.Equal("failed", (string?)run["state"], "Run is failed");
        Cli.Check(((string?)run["runError"]!["message"])!.Contains("beforeRun[0]", StringComparison.Ordinal) && ((string?)run["runError"]!["message"])!.Contains("code 3", StringComparison.Ordinal), "runError.message names the failing hook", run);
        Cli.Check(((string?)run["message"])!.Contains("beforeRun", StringComparison.Ordinal), "top-level message describes the failure (07.02: message is for reading)", "hook named in message", run["message"]);
        Cli.Equal(".rwh/runs/0001/logs/rwh.log", (string?)run["log"], "run reports the rwh.log of the failed preparation");
        Cli.Check(Stand.Exists(".rwh/runs/0001/logs/rwh.log") && !Stand.Exists(".rwh/runs/0001/args.json"), "logs are preserved and the game was never launched", Stand.ScenarioAt(""));
        Cli.Check(!File.Exists(second) && !File.Exists(after), "later beforeRun entries and afterStop are skipped", "no markers");
        var status = await Cli.Call("status");
        Cli.Equal("HOOK_FAILED", (string?)RunError(status)["code"], "status runError is HOOK_FAILED");
        Cli.Equal("null", status["exitCode"]?.ToJsonString(), "exitCode null when the game never ran");
        Cli.Equal("0001", Stand.LatestTarget(), "latest includes failed preparations");
        Cli.Check(Stand.RwhLog().Contains("beforeRun[0] exit=3", StringComparison.Ordinal), "rwh.log records the hook exit", Stand.RwhLog());
    }

    // ------------------------------------------------------------------ stop on every phase
    public static async Task RunStopPhases()
    {
        await Cli.InitFixture();
        string after = Stand.ScenarioAt("after.txt");
        string hooks = $"  afterStop:\n    - {Stand.ShellWrite(after, "after")}\n";
        // preparing: cancelled before a process exists
        Stand.Manifest(Stand.Yaml(hooks: "  beforeRun:\n    - " + Stand.Sleep(60) + "\n" + hooks, timeouts: "  hook: 0\n"));
        var preparing = await Cli.Background("run");
        await Stand.WaitPhase("preparing");
        var stop1 = await Cli.Call("stop");
        var client1 = await preparing.Result();
        Cli.Equal("RUN_CANCELLED", (JsonNode.Parse(client1.Stdout.Trim())!.AsObject())["error"]?.ToString(), "the waiting run client receives RUN_CANCELLED");
        Cli.Equal("1", client1.Code.ToString(), "run client exits 1 on cancellation");
        foreach (var (field, expected) in new[] { ("run", "1"), ("state", "\"finished\""), ("reason", "\"cancelled\""), ("forced", "false"), ("exitCode", "null") })
            Cli.Equal(expected, stop1[field]?.ToJsonString(), $"stop during preparing: {field}");
        Cli.Check(!stop1.ContainsKey("runError") && !File.Exists(after), "cancellation without a fault is finished and skips afterStop", stop1);
        Cli.Check(Stand.Run()!["launched"] == null && Stand.Run()!["hookResults"]!.AsArray().Any(h => h == null) , "no launch time; interrupted hook recorded without a result", Stand.Run());
        Cli.Check(!File.Exists(Stand.At(".rwh/runs/0001/args.json")), "no game process was created", "no args.json");
        // starting: shutdown before readiness
        Stand.Manifest(Stand.Yaml(hooks: hooks));
        var starting = await Cli.Background("run", "--", "delay=8000");
        await Stand.WaitPhase("starting");
        var stopA = await Cli.Background("stop");
        var stopB = await Cli.Background("stop");
        var joined = new[] { await stopA.Result(), await stopB.Result() };
        var client2 = await starting.Result();
        foreach (var j in joined) Cli.Equal("\"failed\"", (j.Json ?? JsonNode.Parse(j.Stdout.Trim())!.AsObject())["state"]?.ToJsonString(), "repeated stop joins the same finalization");
        var stop2 = joined[0].Json ?? JsonNode.Parse(joined[0].Stdout.Trim())!.AsObject();
        foreach (var (field, expected) in new[] { ("run", "2"), ("reason", "\"stopped\""), ("forced", "false"), ("exitCode", "0") })
            Cli.Equal(expected, stop2[field]?.ToJsonString(), $"stop during starting: {field}");
        Cli.Equal("GAME_EXITED_BEFORE_READY", (string?)RunError(stop2)["code"], "any exit before readiness is GAME_EXITED_BEFORE_READY");
        Cli.Equal("GAME_EXITED_BEFORE_READY", (JsonNode.Parse(client2.Stdout.Trim())!.AsObject())["error"]?.ToString(), "run client receives the Run error");
        Cli.Check(File.Exists(after), "afterStop runs after a started game stopped");
        // running
        var running = await Cli.Background("run");
        await Stand.WaitPhase("running");
        var stop3 = await Cli.Call("stop");
        foreach (var (field, expected) in new[] { ("run", "3"), ("state", "\"finished\""), ("reason", "\"stopped\""), ("forced", "false"), ("exitCode", "0") })
            Cli.Equal(expected, stop3[field]?.ToJsonString(), $"stop during running: {field}");
        await running.Result();
        // finished
        var stop4 = await Cli.Call("stop");
        Cli.Equal("\"alreadyIdle\"", stop4["reason"]?.ToJsonString(), "stop after finalization is alreadyIdle");
        Cli.Equal("3", stop4["run"]?.ToString(), "alreadyIdle keeps the last Run number");
    }

    // ------------------------------------------------------------------ supervisor crash and recovery
    public static async Task RunKillRwhs()
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml());
        var client = await Cli.Background("run");
        await Stand.WaitReady();
        var identity = Stand.Run();
        int owner = identity?["owner"]?.GetValue<int>() ?? -1;
        int game = identity?["game"]?["pid"]?.GetValue<int>() ?? -1;
        Cli.Check(owner > 0 && game > 0, "run records owner and game identity", "owner>0 and game.pid>0", identity);
        Cli.KillProcessOnly(owner);
        await Task.Delay(300);
        Cli.Note(OperatingSystem.IsWindows()
            ? $"Process.Kill sent to supervisor pid {owner}; recorded game identity pid {game} (AppContainer/Job Object)"
            : $"SIGKILL sent to supervisor pid {owner}; recorded game identity pid {game} (bwrap wrapper), fixture runs in a PID namespace so liveness is proven by the next status probe");
        var status = await Cli.Call("status");
        foreach (var (field, expected) in new[] { ("run", "1"), ("state", "\"running\""), ("busy", "true"), ("ready", "true"), ("responsive", "true"), ("execState", "\"idle\"") })
            Cli.Equal(expected, status[field]?.ToJsonString(), $"status after supervisor crash: {field}");
        Cli.Check(Stand.Run()!["owner"]!.GetValue<int>() != owner && Stand.Run()!["owner"]!.GetValue<int>() > 0, "a replacement supervisor owns the same Run", owner, Stand.Run());
        Cli.Check(Stand.RwhLog().Contains("Recovering", StringComparison.Ordinal), "rwh.log records the recovery", Stand.RwhLog());
        var exec = await Cli.Call("exec", "Console.WriteLine(1 + 1);");
        Cli.Equal("2" + Stand.Nl, (string?)exec["stdout"], "exec works in the recovered session");
        var clientResult = await client.Result();
        Cli.Note($"original run client ended with exit {clientResult.Code}: {clientResult.Stdout.Trim()}{clientResult.Stderr.Trim()}");
        var stop = await Cli.Call("stop");
        foreach (var (field, expected) in new[] { ("run", "1"), ("state", "\"finished\""), ("reason", "\"stopped\""), ("forced", "false") })
            Cli.Equal(expected, stop[field]?.ToJsonString(), $"stop after recovery: {field}");
        // m-recovery.resume: "On proven exit resume finalization with null unknown exitCode" — after a supervisor
        // crash the reattached game's ExitCode is unreadable on Unix (src/RWH/Supervisor/RunState.cs: Identity.ExitCode),
        // so the recorded exitCode is null or the real code, never an invented value.
        Cli.Check(stop["exitCode"] == null || stop["exitCode"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<int>(out _),
            "stop after recovery: exitCode is null or the real code", "null or integer", stop["exitCode"]);
        Cli.Check(!Stand.RwhLog().Contains("IPC_ERROR", StringComparison.Ordinal) && !Stand.RwhLog().Contains("Exception", StringComparison.Ordinal),
            "recovery finalization logs no IPC_ERROR or exception", "clean rwh.log", Stand.RwhLog());
        Cli.Equal("1", Stand.RunNumbers().Length.ToString(), "recovery does not allocate a new Run");
        Cli.Equal("1", (Stand.RwhLog().Split("Accepted").Length - 1).ToString(), "recovery does not repeat preparation");
    }

    // ------------------------------------------------------------------ forced stop when shutdown is ignored
    public static async Task RunIgnoreShutdown()
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml(timeouts: "  stop: 2\n"));
        var run = await Cli.Call("run", "--", "ignore", "selfexit=60000");
        Cli.Equal("true", run["ready"]?.ToJsonString(), "Run becomes ready");
        var sw = Stopwatch.StartNew();
        var stop = await Cli.Call("stop");
        sw.Stop();
        Cli.Equal("true", stop["forced"]?.ToJsonString(), "stop forces termination at timeouts.stop");
        Cli.Check(sw.ElapsedMilliseconds is >= 1500 and <= 12000, "forced stop happens after the 2 s graceful limit", "1.5–12 s", $"{sw.ElapsedMilliseconds} ms");
        var exit = stop["exitCode"]?.ToString();
        Cli.Check(stop["exitCode"] != null && stop["exitCode"]!.GetValue<int>() != 0, "a forced kill is not reported as exit 0", "nonzero exitCode", exit);
        Cli.Equal("\"stopped\"", stop["reason"]?.ToJsonString(), "reason stays stopped");
        Cli.Equal("finished", (string?)stop["state"], "forced stop after readiness with clean hooks is finished");
        Cli.Note($"forced exit code observed: {exit}");
    }

    // ------------------------------------------------------------------ unresponsive game thread
    public static async Task RunUnresponsive()
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml());
        var run = await Cli.Call("run", "--", "unresponsive");
        Cli.Equal("true", run["ready"]?.ToJsonString(), "Run becomes ready");
        var status = await Cli.Call("status");
        Cli.Equal("false", status["responsive"]?.ToJsonString(), "probe deadline reports responsive false");
        Cli.Equal("null", status["execState"]?.ToJsonString(), "execState is null when the thread does not answer (no stale value)");
        Cli.Equal("true", status["busy"]?.ToJsonString(), "stand is still busy");
        Cli.Equal("\"running\"", status["state"]?.ToJsonString(), "state is not changed by the probe");
        var stop = await Cli.Call("stop");
        Cli.Equal("\"finished\"", stop["state"]?.ToJsonString(), "stop works with an unresponsive runtime");
        Cli.Equal("0", stop["exitCode"]?.ToJsonString(), "game exits through the protocol channel");
    }

    // ------------------------------------------------------------------ hooks on the host, outside the sandbox
    public static async Task RunHooks()
    {
        await Cli.InitFixture();
        string pwd = Stand.ScenarioAt("pwd.txt"), marker = Stand.ScenarioAt("marker.txt"), names = Stand.ScenarioAt("envnames.txt"), out1 = Stand.ScenarioAt("stdout.txt");
        string portable = "echo portable-hook";
        Stand.Manifest(Stand.Yaml(hooks: $"  beforeRun:\n    - {Stand.ShellPwd(pwd)}\n    - {Stand.ShellEnv("RWH_TEST_MARKER", marker)}\n    - {Stand.ShellEnvNames(names)}\n    - {portable}\n  afterStop:\n    - {Stand.ShellAppend(out1, "after")}\n"));
        string? savedMarker = Environment.GetEnvironmentVariable("RWH_TEST_MARKER"), savedSecret = Environment.GetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64"), savedFile = Environment.GetEnvironmentVariable("RWH_STEAM_CONFIG_FILE");
        Environment.SetEnvironmentVariable("RWH_TEST_MARKER", "hook-marker-42");
        Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64", "hook-secret-99");
        Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_FILE", "hook-secret-file-99");
        try
        {
            await Cli.Call("run", "--", "selfexit=600", "exit=0");
            await WaitFinished();
            string pwdText = File.ReadAllText(pwd).Trim();
            Cli.Check(string.Equals(Path.TrimEndingDirectorySeparator(pwdText), Path.TrimEndingDirectorySeparator(Stand.Project), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal),
                "hooks run in the project root", Stand.Project, pwdText);
            Cli.Check(File.ReadAllText(marker).Trim().EndsWith("RWH_TEST_MARKER=hook-marker-42", StringComparison.Ordinal), "hooks receive the host environment", "RWH_TEST_MARKER=hook-marker-42", File.ReadAllText(marker));
            // Unix writes bare names; Windows `set` writes NAME=value lines. Both yield names here.
            string[] env = File.ReadAllLines(names).Select(l => l.Trim()).Where(l => l.Length > 0)
                .Select(l => l.Split('=', 2)[0].Trim()).Where(n => n.Length > 0).ToArray();
            Cli.Check(env.Contains("RWH_TEST_MARKER") && !env.Contains("RWH_STEAM_CONFIG_BASE64") && !env.Contains("RWH_STEAM_CONFIG_FILE"), "Steam secrets are removed from hook environments", env);
            string log = Stand.RwhLog();
            Cli.Check(log.Contains("beforeRun[3] stdout portable-hook", StringComparison.Ordinal) && log.Contains("beforeRun[0] exit=0", StringComparison.Ordinal) && log.Contains("afterStop[0] exit=0", StringComparison.Ordinal),
                "rwh.log records hook output and exit codes; the portable command ran unchanged", log);
            Cli.Check(File.ReadAllText(out1).Trim() == "after", "afterStop ran", out1);
        }
        finally { Environment.SetEnvironmentVariable("RWH_TEST_MARKER", savedMarker); Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64", savedSecret); Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_FILE", savedFile); }

        // Hook timeout: beforeRun failure prevents launch; afterStop timeout fails the Run after the game exited.
        Stand.Manifest(Stand.Yaml(hooks: $"  beforeRun:\n    - {Stand.Sleep(10)}\n", timeouts: "  hook: 1\n"));
        var before = await Cli.Fail("HOOK_TIMEOUT", "run");
        Cli.Check(((string?)before["message"])!.Contains("beforeRun[0]", StringComparison.Ordinal) && !Stand.Exists(".rwh/runs/latest/args.json"), "beforeRun timeout is HOOK_TIMEOUT and the game is not launched", before);
        var sw = Stopwatch.StartNew();
        Stand.Manifest(Stand.Yaml(hooks: $"  afterStop:\n    - {Stand.Sleep(10)}\n", timeouts: "  hook: 1\n"));
        await Cli.Call("run", "--", "selfexit=200", "exit=0");
        var status = await WaitFinished();
        sw.Stop();
        Cli.Equal("failed", (string?)status["state"], "afterStop timeout fails the Run");
        Cli.Equal("HOOK_TIMEOUT", (string?)RunError(status)["code"], "runError is HOOK_TIMEOUT");
        Cli.Check(sw.ElapsedMilliseconds < 8000, "hook limit applies per command and does not wait the full sleep", "< 8 s", $"{sw.ElapsedMilliseconds} ms");
    }

    // ------------------------------------------------------------------ secrets never reach game, hooks, logs or output
    public static async Task IsolationSecrets()
    {
        await Cli.InitFixture();
        string secret = "e2e-secret-" + Guid.NewGuid().ToString("N");
        string marker = "e2e-marker-" + Guid.NewGuid().ToString("N");
        string hookSecret = Stand.ScenarioAt("hook-secret.txt"), hookMarker = Stand.ScenarioAt("hook-marker.txt");
        Stand.Manifest(Stand.Yaml(hooks: $"  beforeRun:\n    - {Stand.ShellEnv("RWH_STEAM_CONFIG_BASE64", hookSecret)}\n    - {Stand.ShellEnv("RWH_STEAM_CONFIG_FILE", hookSecret)}\n    - {Stand.ShellEnv("RWH_TEST_MARKER", hookMarker)}\n"));
        string? savedMarker = Environment.GetEnvironmentVariable("RWH_TEST_MARKER"), savedSecret = Environment.GetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64"), savedFile = Environment.GetEnvironmentVariable("RWH_STEAM_CONFIG_FILE");
        Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64", secret);
        Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_FILE", secret);
        Environment.SetEnvironmentVariable("RWH_TEST_MARKER", marker);
        try
        {
            var run = await Cli.Call("run");
            Cli.Equal("true", run["ready"]?.ToJsonString(), "Run becomes ready");
            var exec = await Cli.Call("exec", "Console.WriteLine(string.Join(\"|\", new[] { Environment.GetEnvironmentVariable(\"RWH_STEAM_CONFIG_BASE64\"), Environment.GetEnvironmentVariable(\"RWH_STEAM_CONFIG_FILE\") }.Select(v => string.IsNullOrEmpty(v) ? \"none\" : v)));");
            Cli.Equal("none|none" + Stand.Nl, (string?)exec["stdout"], "the game process does not see the secret or its path");
            await Cli.Call("stop");
        }
        finally { Environment.SetEnvironmentVariable("RWH_TEST_MARKER", savedMarker); Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64", savedSecret); Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_FILE", savedFile); }
        var access = Stand.Access()!;
        Cli.Check(access["secret"] == null && access["marker"] == null, "neither the secret nor other host variables reach the game environment", access);
        string[] env = Stand.Args()["env"]!.AsArray().Select(e => (string)e!).ToArray();
        Cli.Check(!env.Contains("RWH_STEAM_CONFIG_BASE64") && !env.Contains("RWH_STEAM_CONFIG_FILE") && !env.Contains("RWH_TEST_MARKER"), "secret variable names are absent from the game environment", env);
        string hs = File.ReadAllText(hookSecret).Trim();
        // Both hooks write the same file (each overwrites or appends): every recorded value is empty.
        string[] hookValues = hs.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Cli.Check(hookValues.Length is >= 1 and <= 2 && hookValues.All(v => v.EndsWith("RWH_STEAM_CONFIG_BASE64=", StringComparison.Ordinal) || v.EndsWith("RWH_STEAM_CONFIG_BASE64", StringComparison.Ordinal)
            || v.EndsWith("RWH_STEAM_CONFIG_FILE=", StringComparison.Ordinal) || v.EndsWith("RWH_STEAM_CONFIG_FILE", StringComparison.Ordinal)), "hooks do not receive the secret or its path", "empty values", hs);
        Cli.Check(File.ReadAllText(hookMarker).Trim().EndsWith("RWH_TEST_MARKER=" + marker, StringComparison.Ordinal), "hooks do receive ordinary host variables", marker, File.ReadAllText(hookMarker));
        int files = 0;
        foreach (string path in Directory.EnumerateFiles(Stand.At(".rwh"), "*", SearchOption.AllDirectories))
        {
            files++;
            string text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path));
            if (text.Contains(secret, StringComparison.Ordinal)) Cli.Check(false, $"secret leaked into {path}", "absent", "present");
        }
        Cli.Check(files > 0, "stand files were scanned for the secret", files, "files");
        foreach (var call in Cli.Calls)
            Cli.Check(!call.Stdout.Contains(secret, StringComparison.Ordinal) && !call.Stderr.Contains(secret, StringComparison.Ordinal), $"secret absent from CLI output of rwh {call.Command}", call);
        Cli.Note("the unique test secret was scanned in .rwh/** and all CLI output");
    }

    // ------------------------------------------------------------------ access boundary
    public static async Task IsolationAccess()
    {
        await Cli.InitFixture();
        // init's own manifest has no game section; a display would render the fixture.
        if (Stand.Headless) Stand.Manifest(Stand.Yaml());
        Stand.WriteScenario("control.txt", "control-content");
        string control = Stand.ScenarioAt("control.txt");
        string tempMarker = Stand.Write(".rwh/game/AppData/Temp/persist.txt", "temp");
        string args1 = $"control={control} project={Stand.Project}";
        var run = await Cli.Call("run", "--", args1);
        Cli.Equal("true", run["ready"]?.ToJsonString(), "first Run becomes ready");
        if (OperatingSystem.IsLinux())
        {
            string group = (string)Stand.Run()!["group"]!;
            string pipeDir = "/tmp/rwh-" + group;
            Cli.Equal("700", Convert.ToString((int)File.GetUnixFileMode(pipeDir), 8),
                "/tmp/rwh-<group> is created owner-only (0700) during the Run (A4; 08 IPC)");
            if (Directory.Exists(pipeDir + "/game"))
                Cli.Equal("700", Convert.ToString((int)File.GetUnixFileMode(pipeDir + "/game"), 8),
                    "the game socket directory is owner-only (0700)");
        }
        else Cli.Note("owner-only socket directory permissions are checked on Linux only");
        var exec = await Cli.Call("exec", $"Console.WriteLine(System.IO.File.Exists({Stand.Quote(control)}) + \" \" + System.IO.File.Exists({Stand.Quote(Stand.At("rwh.yaml"))}));");
        Cli.Equal("False False" + Stand.Nl, (string?)exec["stdout"], "exec inside the game cannot read the control file or the project manifest");
        await Cli.Call("stop");
        var access = Stand.Access()!;
        Cli.Check(access["control"]!["readable"]!.GetValue<bool>() == false && access["control"]!["writable"]!.GetValue<bool>() == false, "control file outside the stand is neither readable nor writable", access["control"]);
        Cli.Equal("control-content", File.ReadAllText(control).Trim(), "control file is unchanged");
        Cli.Check(access["projectExists"]!.GetValue<bool>() == false && access["stateReadable"]!.GetValue<bool>() == false, "project root and stand state are hidden", access);
        foreach (string key in new[] { "tempWrite", "gameWrite", "modsWrite", "artifactsWrite" })
            Cli.Check(access[key] == null, $"{key} is allowed inside the sandbox", "null", access[key]);
        Cli.Check(access["childWrite"] == null, "a child shell of the game can write its temp directory", "null", access["childWrite"]);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Cli.Check((string?)access["home"] != home && (string?)access["temp"] != Path.GetTempPath(), "home and temp are redirected", $"{home} / {Path.GetTempPath()}", $"{access["home"]} / {access["temp"]}");
        Cli.Check(access["latest"]!.GetValue<bool>(), ".rwh/runs/latest from the game cwd resolves to the current Run (args.json visible)", access);
        Cli.Note($"fixture latestIsOwn={access["latestIsOwn"]} compares path strings (/artifacts vs /game/RimWorld/.rwh/runs/latest are the same directory) — informational");
        Cli.Check(Stand.Exists(".rwh/game/AppData/Temp/fixture"), "Temp is writable by the game");
        // Temp persists across runs and init, disappears after reset.
        await Cli.InitFixture();
        Cli.Check(Stand.Exists(".rwh/game/AppData/Temp/persist.txt") && Stand.Exists(".rwh/game/AppData/Temp/fixture"), "Temp survives init and runs");
        var second = await Cli.Call("run", "--", $"previous={Stand.At(".rwh/runs/0001")} project={Stand.Project}");
        Cli.Equal("2", second["run"]?.ToString(), "second Run is numbered 2");
        await Cli.Call("stop");
        var access2 = Stand.Access()!;
        Cli.Check(access2["previousExists"]!.GetValue<bool>() == false && access2["latest"]!.GetValue<bool>() == true, "previous Runs are not visible; latest resolves inside the game", access2);
        await Cli.Call("reset", "--yes");
        Cli.Check(!Stand.Exists(".rwh/game/AppData/Temp/persist.txt") && Stand.Exists(".rwh/game/AppData/Temp"), "reset removes Temp content and recreates Temp");
    }

    // ------------------------------------------------------------------ game-written staging links
    public static async Task IsolationStagingLinks()
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml());
        await Cli.Call("run", "--", "delay=0");
        await Cli.Call("stop");
        string target = Stand.ScenarioAt("outside-target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "keep.txt"), "outside");
        string previous = Stand.At(".rwh/game/Previous");
        Cli.Require(!Directory.Exists(previous) && !File.Exists(previous),
            "the Run leaves no Previous staging directory", "absent", SnapshotDirectory(Stand.At(".rwh/game")));
        // The game owns .rwh/game, so it can leave a link there (08.17, 08.20).
        Stand.LinkDirectory(previous, target);
        var refusedPrevious = await Cli.Fail("SOURCE_UNAVAILABLE", "init", "--game-path", Cli.Install);
        Cli.Check(((string?)refusedPrevious["message"])!.Contains("Previous", StringComparison.Ordinal),
            "init refuses a linked .rwh/game/Previous (B1; 08.17)", "message names .rwh/game/Previous", refusedPrevious["message"]);
        Cli.Check(File.ReadAllText(Path.Combine(target, "keep.txt")) == "outside" && Directory.Exists(target),
            "the linked target outside the project is untouched", "keep.txt unchanged", SnapshotDirectory(target));
        Cli.Check(Stand.Exists(".rwh/game/RimWorld/Version.txt"),
            "the working installation is intact after the refusal", "installation intact", SnapshotDirectory(Stand.At(".rwh/game")));
        if (Directory.Exists(previous)) Directory.Delete(previous); else File.Delete(previous);

        string incoming = Stand.At(".rwh/game/Incoming");
        Stand.LinkDirectory(incoming, target);
        var refusedIncoming = await Cli.Fail("SOURCE_UNAVAILABLE", "init", "--game-path", Cli.Install);
        Cli.Check(((string?)refusedIncoming["message"])!.Contains("Incoming", StringComparison.Ordinal),
            "init refuses a linked .rwh/game/Incoming (B1; 08.17)", "message names .rwh/game/Incoming", refusedIncoming["message"]);
        Cli.Check(File.ReadAllText(Path.Combine(target, "keep.txt")) == "outside",
            "the linked target is still untouched", "keep.txt unchanged", SnapshotDirectory(target));
    }

    // ------------------------------------------------------------------ sandbox refusal never starts an unprotected game
    public static async Task IsolationRefusal()
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml());
        if (OperatingSystem.IsWindows()) { Cli.Skip("sandbox mechanism refusal is not simulated on Windows (AppContainer profile cannot be hidden without admin)"); return; }
        string? savedPath = Environment.GetEnvironmentVariable("PATH");
        string privateBin = Stand.ScenarioAt("bin");
        Directory.CreateDirectory(privateBin);
        File.CreateSymbolicLink(Path.Combine(privateBin, "setsid"), "/usr/bin/setsid");
        Environment.SetEnvironmentVariable("PATH", privateBin);
        try
        {
            var refused = await Cli.Raw(true, "", null, "run");
            string? error = (string?)refused.Json?["error"];
            Cli.Equal("SANDBOX_UNAVAILABLE", error, "run without a sandbox mechanism is refused with SANDBOX_UNAVAILABLE");
            Cli.Equal("1", refused.Code.ToString(), "SANDBOX_UNAVAILABLE exits 1");
            string message = (string?)refused.Json?["message"] ?? "";
            Cli.Check(message.Contains("Linux", StringComparison.Ordinal) && message.Contains("Bubblewrap", StringComparison.Ordinal) && message.Contains("bwrap", StringComparison.OrdinalIgnoreCase),
                "message names OS, mechanism and reason", "Linux Bubblewrap … bwrap", message);
            Cli.Check(message.Contains("Check", StringComparison.Ordinal), "message offers a corrective action", "Check system bwrap …", message);
            Cli.Check(refused.Json?["run"] == null && !File.Exists(Stand.State) && !Directory.Exists(Stand.At(".rwh/runs")), "preflight refusal allocates no Run and leaves history untouched", refused);
            var init = await Cli.Call("init");
            Cli.Check(init["changed"] is JsonArray { Count: 0 }, "the stand is intact after the refusal", init);
            Environment.SetEnvironmentVariable("PATH", "/nonexistent");
            var noSetsid = await Cli.Raw(true, "", null, "run");
            Cli.Check((string?)noSetsid.Json?["error"] == "SANDBOX_UNAVAILABLE", "a host without setsid is also reported as SANDBOX_UNAVAILABLE (s-sandbox.failure)", "SANDBOX_UNAVAILABLE", noSetsid);
            Cli.Check(!File.Exists(Stand.State), "no Run was created by the refused attempts", "no run.json", Snapshot(Stand.State));
        }
        finally { Environment.SetEnvironmentVariable("PATH", savedPath); }
    }

    // ------------------------------------------------------------------ display preflight refusals
    public static async Task IsolationDisplayRefusal()
    {
        await Cli.InitFixture();
        // Rendered on purpose: the refusals under test precede any -Headless exemption.
        Stand.Manifest(Stand.Yaml(game: "  args: []\n"));
        if (!OperatingSystem.IsLinux()) { Cli.Skip("Linux display preflight is verified on Linux only"); return; }
        string? savedDisplay = Environment.GetEnvironmentVariable("DISPLAY");
        string? savedWayland = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        string? savedAuth = Environment.GetEnvironmentVariable("XAUTHORITY");
        string? savedXdg = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        string xdg = Stand.ScenarioAt("xdg");
        Directory.CreateDirectory(xdg);
        File.SetUnixFileMode(xdg, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", xdg);
        try
        {
            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", null);
            Environment.SetEnvironmentVariable("XAUTHORITY", null);
            Environment.SetEnvironmentVariable("DISPLAY", ":97");
            var missingX = await Cli.Raw(true, "", null, "run");
            Cli.Check((string?)missingX.Json?["error"] == "SANDBOX_UNAVAILABLE" &&
                ((string?)missingX.Json?["message"])!.Contains("X socket", StringComparison.Ordinal) &&
                missingX.Json?["run"] != null && missingX.Json?["log"] != null,
                "a DISPLAY whose X socket is missing fails with SANDBOX_UNAVAILABLE naming the run and log (B14; 08.19)",
                "SANDBOX_UNAVAILABLE, X socket, run and log", missingX);

            Environment.SetEnvironmentVariable("DISPLAY", null);
            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", "rwh-missing-wayland");
            var missingWayland = await Cli.Raw(true, "", null, "run");
            Cli.Check((string?)missingWayland.Json?["error"] == "SANDBOX_UNAVAILABLE" &&
                ((string?)missingWayland.Json?["message"])!.Contains("Wayland socket", StringComparison.Ordinal),
                "a WAYLAND_DISPLAY whose socket is missing fails with SANDBOX_UNAVAILABLE (B14; 08.19)",
                "SANDBOX_UNAVAILABLE, Wayland socket", missingWayland);

            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", null);
            Environment.SetEnvironmentVariable("DISPLAY", "host:0");
            var remoteDisplay = await Cli.Raw(true, "", null, "run");
            Cli.Check((string?)remoteDisplay.Json?["error"] == "SANDBOX_UNAVAILABLE" &&
                ((string?)remoteDisplay.Json?["message"])!.Contains("not a local X server", StringComparison.Ordinal),
                "an unsupported DISPLAY value fails with SANDBOX_UNAVAILABLE (B14)", "SANDBOX_UNAVAILABLE, not a local X server", remoteDisplay);

            Cli.Check(Stand.RunNumbers().All(n => !Stand.Exists($".rwh/runs/{n:D4}/args.json")),
                "none of the display refusals created a game process", "no args.json", SnapshotDirectory(Stand.At(".rwh/runs")));
            var status = await Cli.Call("status");
            Cli.Check((string?)status["state"] == "failed" && status["busy"]?.GetValue<bool>() == false &&
                RunError(status)["code"]?.ToString() == "SANDBOX_UNAVAILABLE",
                "the refused attempt is a failed Run with SANDBOX_UNAVAILABLE, never busy", "failed/SANDBOX_UNAVAILABLE", status);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DISPLAY", savedDisplay);
            Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", savedWayland);
            Environment.SetEnvironmentVariable("XAUTHORITY", savedAuth);
            Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", savedXdg);
        }
    }

    // ------------------------------------------------------------------ history rotation
    static async Task QuickRun()
    {
        await Cli.Call("run", "--", "selfexit=60", "exit=0");
        await WaitFinished();
    }

    public static async Task HistoryRotation()
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml());
        for (int i = 0; i < 7; i++) await QuickRun();
        Cli.Equal("3,4,5,6,7", string.Join(',', Stand.RunNumbers()), "default keep 5 rotates at acceptance");
        Cli.Equal("0007", Stand.LatestTarget(), "latest follows the newest attempt");
        var status = await Cli.Call("status");
        Cli.Equal(".rwh/runs/0007/logs/Player.log", (string?)status["log"], "log path is numbered, not latest/");
        Cli.Check(Stand.Exists(".rwh/runs/0005/logs/rwh.log") && Stand.Exists(".rwh/runs/0005/screenshots"), "retained Runs keep logs and screenshots directories");
        Stand.Manifest(Stand.Yaml(runs: "  keep: 0\n"));
        for (int i = 0; i < 2; i++) await QuickRun();
        Cli.Equal("3,4,5,6,7,8,9", string.Join(',', Stand.RunNumbers()), "keep 0 disables rotation");
        Stand.Manifest(Stand.Yaml(runs: "  keep: 2\n"));
        await QuickRun();
        Cli.Equal("9,10", string.Join(',', Stand.RunNumbers()), "keep 2 keeps the last two attempts");
        // A failed preparation counts as an attempt too.
        Stand.Manifest(Stand.Yaml(runs: "  keep: 3\n", hooks: $"  beforeRun:\n    - {Stand.ShellExit(1)}\n"));
        await Cli.Fail("HOOK_FAILED", "run");
        Cli.Equal("9,10,11", string.Join(',', Stand.RunNumbers()), "a failed preparation is retained and rotates history");
    }

    // ------------------------------------------------------------------ mod composition
    public static async Task ModsOrder()
    {
        await Cli.InitFixture();
        Stand.LocalMod("author.local", "mods/local");
        Stand.Write("mods/local/skip/file.txt", "skipped");
        Stand.Write("mods/local/keep.txt", "kept");
        Stand.Manifest(Stand.Yaml(mods: "  author.local:\n    path: mods/local\n    exclude: [skip/]\n", profiles: "  default: [author.local]\n"));
        var mismatch = await Cli.Fail("MOD_LIST_MISMATCH", "run", "--", "mismatch");
        Cli.Equal("running", (string?)mismatch["state"], "a mismatched session stays available");
        EqualMods([Core, Runtime, "author.local"], mismatch["expectedMods"], "expectedMods: user order kept, Runtime inserted after Core by the tie rule");
        EqualMods(["author.local", Runtime, Core], mismatch["actualMods"], "actualMods reports what the game loaded");
        var status = await Cli.Call("status");
        Cli.Equal("MOD_LIST_MISMATCH", (string?)RunError(status)["code"], "status runError is MOD_LIST_MISMATCH");
        Cli.Equal("false", status["ready"]?.ToJsonString(), "mismatch is never ready");
        var live = await Cli.Call("exec", "Console.WriteLine(\"live\");");
        Cli.Equal("live" + Stand.Nl, (string?)live["stdout"], "exec is available in a mismatched live session");
        await Cli.Call("stop");
        Cli.Check(!Directory.Exists(Stand.At(".rwh/game/RimWorld/Mods/author.local/skip")) && Stand.Exists(".rwh/game/RimWorld/Mods/author.local/keep.txt"), "local mod is copied after exclude");

        var ok = await Cli.Call("run");
        EqualMods([Core, Runtime, "author.local"], Stand.Run()!["expectedMods"], "consistent order on the next run");
        var modsConfig = System.Xml.Linq.XDocument.Load(Stand.At(".rwh/game/AppData/Config/ModsConfig.xml")).Root!;
        EqualMods([Core, Runtime, "author.local"], Stand.Node(modsConfig.Element("activeMods")!.Elements().Select(x => x.Value).ToArray()), "ModsConfig.xml carries the expected order");
        await Cli.Call("stop");
        var without = await Cli.Call("run", "--without", "author.local");
        EqualMods([Core, Runtime], Stand.Run()!["expectedMods"], "--without removes the mod for one Run");
        Cli.Check(!Directory.Exists(Stand.At(".rwh/game/RimWorld/Mods/author.local")), "removed mod leaves working Mods");
        await Cli.Call("stop");
        var with = await Cli.Call("run", "--with", "author.local", "--with", "author.local");
        EqualMods([Core, Runtime, "author.local"], Stand.Run()!["expectedMods"], "repeated --with is idempotent");
        await Cli.Call("stop");
    }

    // ------------------------------------------------------------------ game arguments
    public static async Task RunArgs()
    {
        await Cli.InitFixture();
        // The first game argument is arbitrary to the ordering under test; -NoWindow needs a display.
        string first = Stand.Headless ? "-Headless" : "-NoWindow";
        Stand.Manifest(Stand.Yaml(game: $"  args:\n    - {first}\n    - delay=0\n"));
        var run = await Cli.Call("run", "--", "extra arg", "-quicktest", "-ping");
        Cli.Equal("true", run["ready"]?.ToJsonString(), "Run becomes ready");
        var args = Stand.Args();
        Cli.Equal($"-savedatafolder=../AppData|{first}|delay=0|extra arg|-quicktest|-ping", string.Join('|', args["args"]!.AsArray().Select(a => (string?)a)), "game.args then literal -- arguments in order, savedatafolder first");
        Cli.Note($"recorded game identity pid {Stand.Run()!["game"]!["pid"]}; fixture pid {args["pid"]}");
        var access = Stand.Access()!;
        string install = Path.TrimEndingDirectorySeparator(Stand.At(".rwh/game/RimWorld"));
        foreach (var (source, cwdValue) in new[] { ("args.json", (string?)args["cwd"] ?? ""), ("access.json", (string?)access["cwd"] ?? "") })
        {
            if (OperatingSystem.IsWindows())
                Cli.Check(string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(cwdValue)), install, StringComparison.OrdinalIgnoreCase),
                    $"{source}: game cwd is the host installation inside the Windows stand (no path mapping)", install, cwdValue);
            else
                Cli.Check(cwdValue.EndsWith("RimWorld", StringComparison.OrdinalIgnoreCase) && cwdValue != install,
                    $"{source}: game cwd is the installation inside the sandbox", "…/game/RimWorld, not the host path", cwdValue);
        }
        await Cli.Call("stop");
    }

    // ------------------------------------------------------------------ interrupting the CLI
    public static async Task RunInterrupt()
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml());
        if (OperatingSystem.IsWindows()) { Cli.Skip("Ctrl+C checks need a console control event and run on Linux only"); return; }
        using var process = Cli.Interruptible(Stand.Project, "--json", "run", "--", "delay=3000");
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        await Task.Delay(800);
        bool exited = false;
        // A heavily loaded host may delay the CLI's signal handler; repeat the signal while it waits.
        for (int attempt = 0; attempt < 20 && !exited; attempt++) { Cli.Signal(process.Id, "INT"); exited = process.WaitForExit(500); }
        string text = await stdout;
        Cli.Check(exited && process.ExitCode == 130 && (string?)JsonNode.Parse(text.Trim())?["error"] == "INTERRUPTED", "Ctrl+C during run exits 130 with INTERRUPTED", "130 INTERRUPTED", $"exit {process.ExitCode}: {text}");
        var status = await Cli.Call("status");
        Cli.Equal("true", status["busy"]?.ToJsonString(), "the accepted Run continues after the client is interrupted");
        await Stand.WaitReady();

        using var exec = Cli.Interruptible(Stand.Project, "--json", "exec", "Console.Write(\"s\"); await Task.Delay(8000); Console.Write(\"e\");");
        var eo = exec.StandardOutput.ReadToEndAsync(); var ee = exec.StandardError.ReadToEndAsync();
        await Task.Delay(1500);
        for (int attempt = 0; attempt < 20 && !exec.HasExited; attempt++) { Cli.Signal(exec.Id, "INT"); exec.WaitForExit(500); }
        string etext = await eo;
        Cli.Check(exec.ExitCode == 130 && (string?)JsonNode.Parse(etext.Trim())?["error"] == "INTERRUPTED" && (string?)JsonNode.Parse(etext.Trim())?["stdout"] == "s",
            "Ctrl+C during exec exits 130 with INTERRUPTED and the output so far", "130, stdout \"s\"", $"exit {exec.ExitCode}: {etext} {await ee}");
        string? state = await Stand.WaitExecState(["cancelling", "idle"], 5000);
        Cli.Check(state == "cancelling", "status shows cancelling while the interrupted script finishes", "cancelling", state);
        await Stand.WaitExecIdle(12000);
        await Cli.Call("stop");
        var stopped = await Cli.Call("status");
        Cli.Equal("false", stopped["busy"]?.ToJsonString(), "the stand is free after stop");
    }

    // ------------------------------------------------------------------ exec basics
    public static async Task ExecBasic()
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml(timeouts: "  exec: 30\n"));
        await Cli.Call("run");
        var hello = await Cli.Call("exec", "Console.WriteLine(\"42\");");
        Cli.Equal("42" + Stand.Nl, (string?)hello["stdout"], "explicit stdout");
        Cli.Equal("", (string?)hello["stderr"], "stderr is present and empty");
        Cli.Check(!hello.ContainsKey("error") && !hello.ContainsKey("run"), "exec JSON has only stdout and stderr", hello);
        var err = await Cli.Call("exec", "Console.Error.Write(\"e\");");
        Cli.Equal("", (string?)err["stdout"], "stdout stays empty");
        Cli.Equal("e", (string?)err["stderr"], "stderr without newline is exact");
        var plain = await Cli.Plain("exec", "Console.WriteLine(\"plain\"); Console.Error.Write(\"err\");");
        Cli.Check(plain.Code == 0 && plain.Stdout == "plain" + Stand.Nl && plain.Stderr == "err", "plain mode streams once without JSON", "plain\\n / err", plain);
        var unicode = await Cli.Call("exec", "var s = \"Νέα\\nαποικία\";\nConsole.Write(s);");
        Cli.Equal("Νέα\nαποικία", (string?)unicode["stdout"], "multiline argument with Unicode and embedded newline");
        var stdin = await Cli.CallStdin("Console.WriteLine(\"from stdin\");\n", "exec");
        Cli.Equal("from stdin" + Stand.Nl, (string?)stdin["stdout"], "redirected stdin");
        Stand.Write("s.csx", "Console.WriteLine(\"file\");");
        var file = await Cli.Call("exec", "--file", "s.csx");
        Cli.Equal("file" + Stand.Nl, (string?)file["stdout"], "--file relative to the invocation directory");
        var absolute = await Cli.Call("exec", "--file", Stand.At("s.csx"));
        Cli.Equal("file" + Stand.Nl, (string?)absolute["stdout"], "--file absolute path");
        var inSub = await Cli.CallIn(Stand.At(".rwh/runs"), "exec", "--file", "../../s.csx");
        Cli.Equal("file" + Stand.Nl, (string?)inSub["stdout"], "--file from a subdirectory resolves from the invocation directory");
        var api = await Cli.Call("exec", "Console.WriteLine(RWHRuntime.RWH.CancellationToken.IsCancellationRequested); await RWHRuntime.RWH.WaitFrames(3); Console.WriteLine(typeof(Verse.NoGame).FullName);");
        Cli.Equal("False" + Stand.Nl + "Verse.NoGame" + Stand.Nl, (string?)api["stdout"], "default imports and RWH primitives are available");
        var custom = await Cli.Call("exec", "using System.Text;\nConsole.WriteLine(Encoding.UTF8.WebName);");
        Cli.Equal("utf-8" + Stand.Nl, (string?)custom["stdout"], "script-level using works");
        var retained = await Cli.Fail("COMPILE_ERROR", "exec", "Console.WriteLine(Encoding.UTF8.WebName);");
        Cli.Check(((string?)retained["message"])!.Contains("Encoding", StringComparison.Ordinal), "imports are not retained between calls", retained["message"], retained);
        var background = await Cli.BackgroundIn(null, ["exec", "await Task.Delay(3000); Console.WriteLine(\"late\");"]);
        await Task.Delay(1200);
        var running = await Cli.Call("status");
        Cli.Equal("\"running\"", running["execState"]?.ToJsonString(), "status shows a running script");
        var busy = await Cli.Fail("EXEC_BUSY", "exec", "Console.WriteLine(1);");
        Cli.Check(((string?)busy["message"])!.Contains("Another script", StringComparison.Ordinal) && !busy.ContainsKey("stdout"), "concurrent exec is EXEC_BUSY before acceptance", busy);
        await Stand.WaitExecIdle();
        var bg = await background.Result();
        Cli.Equal("late" + Stand.Nl, (string?)JsonNode.Parse(bg.Stdout.Trim())!["stdout"], "the first script finished normally");
        var next = await Cli.Call("exec", "Console.WriteLine(\"next\");");
        Cli.Equal("next" + Stand.Nl, (string?)next["stdout"], "the next exec is independent");
        var unlimited = await Cli.Call("exec", "--timeout", "0", "await Task.Delay(2500); Console.WriteLine(\"unlimited\");");
        Cli.Equal("unlimited" + Stand.Nl, (string?)unlimited["stdout"], "--timeout 0 disables the limit");
        await Cli.Call("stop");
    }

    // ------------------------------------------------------------------ compile, runtime and source errors
    public static async Task ExecErrors()
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml());
        await Cli.Call("run");
        var compile = await Cli.Fail("COMPILE_ERROR", "exec", "Console.WriteLine(1+);");
        Cli.Check(((string?)compile["message"])!.Contains("error CS", StringComparison.Ordinal) && ((string?)compile["message"])!.Contains(".csx(", StringComparison.Ordinal) && Regex.IsMatch((string)compile["message"]!, @"\(\d+,\d+\)"),
            "compile error carries file, line, column and compiler code", "file.csx(line,col): error CSxxxx", compile["message"]);
        Cli.Check(compile["stdout"]!.GetValue<string>() == "" && compile["stderr"]!.GetValue<string>() == "", "after acceptance stdout and stderr are present even when empty (m-output.streams)", compile);
        var script = await Cli.Fail("SCRIPT_ERROR", "exec", "throw new Exception(\"boom-e2e\");");
        Cli.Check(((string?)script["message"])!.Contains("boom-e2e", StringComparison.Ordinal), "runtime error carries the exception", script["message"], script);
        var output = await Cli.Fail("SCRIPT_ERROR", "exec", "Console.WriteLine(\"before\"); throw new Exception(\"after-output\");");
        Cli.Equal("before" + Stand.Nl, (string?)output["stdout"], "output before the error is kept");
        int before = Stand.Execs().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        var reference = await Cli.Fail("COMPILE_ERROR", "exec", "#r \"System.Data\"");
        Cli.Check(((string?)reference["message"])!.Contains("#r", StringComparison.Ordinal) && Stand.Execs().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == before, "#r is rejected on the CLI before transmission", reference["message"]);
        var both = await Cli.Fail("SCRIPT_ERROR", "exec", "Console.Error.Write(\"w\"); Console.Write(\"o\"); throw new Exception(\"x\");");
        Cli.Equal("o", (string?)both["stdout"], "stdout kept on error");
        Cli.Equal("w", (string?)both["stderr"], "stderr kept on error");
        await Cli.Call("stop");
    }

    // ------------------------------------------------------------------ exec timeout and cancellation
    public static async Task ExecTimeout()
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml());
        await Cli.Call("run");
        // The script ignores the token on purpose: it keeps running after cancellation so the
        // cancelling state and EXEC_BUSY can be observed, then really finishes.
        string script = "Console.Write(\"a\"); Console.Error.Write(\"w\"); Console.WriteLine(\"Νέα\"); await Task.Delay(4000); Console.Write(\"b\");";
        var sw = Stopwatch.StartNew();
        var timedOut = await Cli.Fail("EXEC_TIMEOUT", "exec", "--timeout", "3", script);
        sw.Stop();
        Cli.Check(sw.ElapsedMilliseconds < 6500, "CLI returns EXEC_TIMEOUT before the script finishes", "< 6.5 s", $"{sw.ElapsedMilliseconds} ms");
        Cli.Equal("aΝέα" + Stand.Nl, (string?)timedOut["stdout"], "stdout collected until the timeout (Write then WriteLine, no newline between)");
        Cli.Equal("w", (string?)timedOut["stderr"], "stderr collected until the timeout");
        Cli.Check(((string?)timedOut["message"])!.Contains("Cancellation requested", StringComparison.Ordinal), "message says cancellation was requested", timedOut["message"]);
        var status = await Cli.Call("status");
        Cli.Equal("\"cancelling\"", status["execState"]?.ToJsonString(), "status shows cancelling while the script delays cancellation");
        Cli.Equal("true", status["busy"]?.ToJsonString(), "the game session is preserved");
        await Cli.Fail("EXEC_BUSY", "exec", "Console.WriteLine(1);");
        await Stand.WaitExecIdle(10000);
        var plain = await Cli.PlainStdin("", "exec", "--timeout", "3", script);
        Cli.Check(plain.Code == 1 && plain.Stdout == "aΝέα" + Stand.Nl && plain.Stderr.StartsWith("w", StringComparison.Ordinal) && !plain.Stderr.Contains("Νέα", StringComparison.Ordinal),
            "plain mode prints each fragment once", "stdout aΝέα\\n, stderr w…", plain);
        await Stand.WaitExecIdle(10000);
        var idle = await Cli.Call("status");
        Cli.Equal("\"idle\"", idle["execState"]?.ToJsonString(), "execState returns to idle only after the script actually finished");
        var next = await Cli.Call("exec", "Console.WriteLine(RWHRuntime.RWH.CancellationToken.IsCancellationRequested);");
        Cli.Equal("False" + Stand.Nl, (string?)next["stdout"], "the next exec gets an independent token");
        var swCoop = Stopwatch.StartNew();
        var cancelled = await Cli.Fail("EXEC_TIMEOUT", "exec", "--timeout", "2", "Console.Write(\"c\"); await Task.Delay(5000, RWHRuntime.RWH.CancellationToken); await Task.Delay(5000, RWHRuntime.RWH.CancellationToken);");
        swCoop.Stop();
        Cli.Equal("c", (string?)cancelled["stdout"], "cooperative script: output collected before the deadline");
        // The script's two token-aware delays take 10 s in total; cooperative cancellation (07.25)
        // must end it at the 2 s deadline instead of letting it run to the end. The bound leaves
        // room for slower process startup on Windows while still far below the uncancelled run.
        Cli.Check(swCoop.ElapsedMilliseconds < 6000, "cooperative cancellation ends the script at the deadline (07.25)", "< 6 s (uncancelled 10 s)", $"{swCoop.ElapsedMilliseconds} ms");
        await Stand.WaitExecIdle(10000);
        var released = await Cli.Call("status");
        Cli.Equal("\"idle\"", released["execState"]?.ToJsonString(), "after a cancelled cooperative script the exec slot is idle again (07.20)");
        var nextToken = await Cli.Call("exec", "Console.WriteLine(RWHRuntime.RWH.CancellationToken.IsCancellationRequested);");
        Cli.Equal("False" + Stand.Nl, (string?)nextToken["stdout"], "the exec after a cancelled one gets an independent token (07.25)");
        await Stand.WaitExecIdle(10000);
        var stop = await Cli.Call("stop");
        Cli.Equal("\"finished\"", stop["state"]?.ToJsonString(), "the session stopped normally after timeouts");
    }

    // ------------------------------------------------------------------ #load source set
    public static async Task ExecSources()
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml());
        await Cli.Call("run");
        Stand.Write("lib/helpers.csx", "int Helper() { return 7; }\n");
        Stand.Write("lib/inner.csx", "#load \"../lib2/more.csx\"\nint Inner() { return More() + 1; }\n");
        Stand.Write("lib2/more.csx", "int More() { return 10; }\n");
        Stand.Write("sub/main.csx", "#load \"../lib/inner.csx\"\nConsole.WriteLine(Helper2());\n");
        Stand.Write("lib/inner2.csx", "#load \"helpers.csx\"\n#load \"inner.csx\"\nint Helper2() { return Helper() + Inner(); }\n");
        Stand.Write("sub/main.csx", "#load \"../lib/inner2.csx\"\nConsole.WriteLine(Helper2());\n");
        Stand.WriteScenario("outside/outer.csx", "int Outer() { return 100; }\n");
        string outside = Stand.ScenarioAt("outside/outer.csx");
        var nested = await Cli.Call("exec", "--file", "sub/main.csx");
        Cli.Equal("18" + Stand.Nl, (string?)nested["stdout"], "nested relative #load across directories");
        var absolute = await Cli.Call("exec", $"#load {Stand.Quote(outside)}\nConsole.WriteLine(Outer());");
        Cli.Equal("100" + Stand.Nl, (string?)absolute["stdout"], "absolute #load outside the project is read by the CLI");
        var notVisible = await Cli.Call("exec", $"Console.WriteLine(System.IO.File.Exists({Stand.Quote(Stand.At("lib/helpers.csx"))}));");
        Cli.Equal("False" + Stand.Nl, (string?)notVisible["stdout"], "the game cannot see the host source file: content was transmitted");
        var fromSub = await Cli.CallIn(Stand.At("sub"), "exec", "--file", "main.csx");
        Cli.Equal("18" + Stand.Nl, (string?)fromSub["stdout"], "--file relative to the invocation cwd from a subdirectory");
        var stdinSub = await Cli.CallIn(Stand.At("sub"), "exec", "#load \"main.csx\"");
        Cli.Equal("18" + Stand.Nl, (string?)stdinSub["stdout"], "#load in an argument resolves against the invocation cwd (07.19)");
        var stdinRoot = await Cli.CallStdin("#load \"sub/main.csx\"", "exec");
        Cli.Equal("18" + Stand.Nl, (string?)stdinRoot["stdout"], "#load in stdin resolves against the invocation cwd");
        var missing = await Cli.Fail("SOURCE_READ_FAILED", "exec", "#load \"missing.csx\"");
        Cli.Check(((string?)missing["message"])!.Contains("missing.csx", StringComparison.Ordinal) && ((string?)missing["message"])!.Contains("exec", StringComparison.Ordinal), "missing source names the path and the inclusion site", missing["message"]);
        int before = Stand.Execs().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        Stand.Write("lib/deep.csx", "#load \"nowhere.csx\"\n");
        var deepMissing = await Cli.Fail("SOURCE_READ_FAILED", "exec", "#load \"lib/deep.csx\"");
        Cli.Check(((string?)deepMissing["message"])!.Contains("nowhere.csx", StringComparison.Ordinal) && ((string?)deepMissing["message"])!.Contains("deep.csx", StringComparison.Ordinal), "unavailable nested source reports path and including file", deepMissing["message"]);
        Stand.Write("a.csx", "#load \"b.csx\"\n");
        Stand.Write("b.csx", "#load \"a.csx\"\n");
        var cycle = await Cli.Fail("SOURCE_READ_FAILED", "exec", "--file", "a.csx");
        Cli.Check(((string?)cycle["message"])!.Contains("cyclic", StringComparison.Ordinal), "cyclic #load is refused", cycle["message"]);
        await Cli.Fail("SOURCE_READ_FAILED", "exec", "#load \"lib\"");
        Cli.Equal(before.ToString(), Stand.Execs().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length.ToString(), "no refused source set reached the runtime");
        var after = await Cli.Call("exec", "Console.WriteLine(\"still\");");
        Cli.Equal("still" + Stand.Nl, (string?)after["stdout"], "the session is usable after source errors");
        await Cli.Call("stop");
    }

    // The client that triggers recovery can answer while the replacement owner is still
    // finalizing (on Windows the first status showed `finalizing` and the Run failed a moment
    // later). Poll the snapshot without extra status calls, then take one authoritative answer.
    static async Task<CallResult> RecoveryStatus(int timeoutMs = 15000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                if (Stand.Run()?["state"]?.GetValue<string>() is { } phase
                    && phase is "failed" or "finished" && !Stand.Busy()) break;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            await Task.Delay(50);
        }
        return await Cli.Raw(true, "", null, "status");
    }

    // ------------------------------------------------------------------ saved stop survives a crash during beforeRun
    // Starts a Run with a long beforeRun, stops it, SIGKILLs the owner as soon as stopAt is in
    // run.json, then asks status to recover. No game may start; the interrupted hook is uncertain
    // (08.02) and the never-launched attempt must finalize with an error, not remain busy.
    static async Task<(CallResult Status, CallResult Stop, CallResult Run, bool Saved, bool Recovered)> CrashAfterStopDuringHook(string hook)
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml(hooks: $"  beforeRun:\n    - {hook}\n", timeouts: "  hook: 0\n"));
        var run = await Cli.Background("run");
        await Stand.WaitUntil("run.json records the beforeRun hook", () => Stand.Run()?["hookGroup"] != null && Stand.Run()?["hook"] != null, 15000, 5);
        int owner = Stand.Run()?["owner"]?.GetValue<int>() ?? -1;
        var stop = await Cli.Background("stop");
        bool saved = false;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 5000)
        {
            try
            {
                if (Stand.Text(".rwh/state/run.json").Contains("\"stopAt\":\"", StringComparison.Ordinal)) { saved = true; break; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            await Task.Delay(1);
        }
        // The owner cancels the hook immediately after saving stopAt; kill it while the hook is
        // still marked in run.json so the saved stop is the only thing that can stop the tree.
        if (saved && owner > 0) Cli.KillProcessOnly(owner);
        var stopResult = await stop.Result();
        // This status call starts recovery; then wait for that recovery to finalize.
        _ = await Cli.Raw(true, "", null, "status");
        bool recovered = Stand.RwhLog().Contains("Recovering", StringComparison.Ordinal);
        var status = await RecoveryStatus();
        var runResult = await run.Result();
        return (status, stopResult, runResult, saved, recovered);
    }

    public static async Task RunStopRecovery()
    {
        // The trailing command keeps the shell as the hook process instead of exec'ing sleep,
        // isolating the saved-stop/crash contract from identity of the hook process. On Windows
        // the hook starts many children so terminating its Job Object takes long enough to
        // observe stopAt, then kill the owner, before the normal cancellation finishes.
        string hook;
        if (OperatingSystem.IsWindows())
        {
            Stand.Write("scripts/slow-hook.cmd", "@echo off\r\nfor /L %%i in (1,1,100) do start /b ping -n 60 127.0.0.1 > NUL\r\nping -n 61 127.0.0.1 > NUL\r\n");
            hook = "scripts\\slow-hook.cmd";
        }
        else hook = "sleep 60; true";
        var (status, _, _, saved, recovered) = await CrashAfterStopDuringHook(hook);
        Cli.Check(saved, "the stop request is saved in run.json as soon as it is received (B3)",
            "stopAt present", Snapshot(Stand.State));
        Cli.Check(recovered, "the next client recovers the interrupted Run instead of starting a new one",
            "Recovering in rwh.log", Stand.RwhLog());
        Cli.Check(status.Code == 0 && (string?)status.Json?["state"] == "failed" && status.Json?["busy"]?.GetValue<bool>() == false,
            "recovery finishes the never-launched attempt with an error and frees the stand (08.02: complete the attempt with an error)",
            "failed, exit 0, busy false", status);
        Cli.Check(status.Json?["run"]?.ToString() == "1", "recovery keeps the same Run number", "1", status.Json?["run"]);
        Cli.Check(status.Json?["exitCode"] == null && !Stand.Exists(".rwh/runs/0001/args.json"),
            "no game was launched and exitCode is null", "no args.json, exitCode null", status);
        var errors = Stand.Errors(Stand.Run()!).ToHashSet();
        Cli.Check(errors.Contains("HOOK_OUTCOME_UNKNOWN"),
            "the interrupted hook is recorded as HOOK_OUTCOME_UNKNOWN and is not repeated (08.02)",
            "HOOK_OUTCOME_UNKNOWN", string.Join(",", errors));
        Cli.Check(Stand.Run()!["hook"] == null && Stand.Run()!["hookGroup"] == null,
            "the interrupted hook tree was stopped and cleared", "hook and hookGroup null", Snapshot(Stand.State));
        Cli.Check(Stand.Run()!["stopAt"] != null, "the saved stop request remains in the recovered snapshot",
            "stopAt present", Snapshot(Stand.State));
    }

    // A stop request saved while the game is live is the only reason a recovered Run stops:
    // the fixture ignores shutdown, so the owner must be killed while the Run is still running.
    public static async Task RunStopRecoveryLive()
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml(timeouts: "  stop: 3\n"));
        var run = await Cli.Call("run", "--", "ignore", "selfexit=60000");
        Cli.Equal("true", run["ready"]?.ToJsonString(), "Run becomes ready");
        int owner = Stand.Run()?["owner"]?.GetValue<int>() ?? -1;
        var stop = await Cli.Background("stop");
        bool saved = false;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 5000)
        {
            try
            {
                if (Stand.Text(".rwh/state/run.json").Contains("\"stopAt\":\"", StringComparison.Ordinal)) { saved = true; break; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            await Task.Delay(1);
        }
        if (saved && owner > 0) Cli.KillProcessOnly(owner);
        await stop.Result();
        Cli.Check(saved, "the stop request is saved in run.json while the game is live (B3)",
            "stopAt present", Snapshot(Stand.State));
        var first = await Cli.Raw(true, "", null, "status");
        Cli.Check(Stand.RwhLog().Contains("Recovering", StringComparison.Ordinal),
            "the next client recovers the live Run instead of starting a new one", "Recovering in rwh.log", Stand.RwhLog());
        JsonObject last = first.Json ?? new JsonObject();
        sw.Restart();
        while (sw.ElapsedMilliseconds < 20000 && last["busy"]?.GetValue<bool>() == true)
        {
            await Task.Delay(150);
            last = await Cli.Call("status");
        }
        Cli.Check(last["busy"]?.GetValue<bool>() == false && (string?)last["state"] == "finished" &&
            (string?)Stand.Run()!["reason"] == "stopped" && Stand.Run()!["forced"]?.GetValue<bool>() == true,
            "recovery honors the saved stop and finishes the live Run as stopped (08.02)", "finished, reason stopped, forced true, not busy", last);
        Cli.Check(last["exitCode"] == null || last["exitCode"] is JsonValue code && code.TryGetValue<int>(out _),
            "recovered exitCode is null or the real code, never invented", "null or integer", last["exitCode"]);
        Cli.Check(Stand.RwhLog().Contains("Finalized stopped", StringComparison.Ordinal), "rwh.log records the stopped finalization", "Finalized stopped", Stand.RwhLog());
    }

    // A plain beforeRun crash (no stop request) with a shell that execs its last command.
    // The recorded hook identity stays at the shell while /proc/<pid>/exe becomes the command.
    static async Task<(CallResult Status, CallResult Run, bool Recovered)> CrashDuringHook(string hook, int afterHookMs)
    {
        await Cli.InitFixture();
        Stand.Manifest(Stand.Yaml(hooks: $"  beforeRun:\n    - {hook}\n", timeouts: "  hook: 0\n"));
        var run = await Cli.Background("run");
        await Stand.WaitUntil("run.json records the beforeRun hook", () => Stand.Run()?["hookGroup"] != null && Stand.Run()?["hook"] != null, 15000, 5);
        int owner = Stand.Run()?["owner"]?.GetValue<int>() ?? -1;
        if (afterHookMs > 0) await Task.Delay(afterHookMs);
        if (owner > 0) Cli.KillProcessOnly(owner);
        // This status call starts recovery; then wait for that recovery to finalize.
        _ = await Cli.Raw(true, "", null, "status");
        bool recovered = Stand.RwhLog().Contains("Recovering", StringComparison.Ordinal);
        var status = await RecoveryStatus();
        var runResult = await run.Result();
        return (status, runResult, recovered);
    }

    public static async Task RunStopRecoveryHookIdentity()
    {
        // The shell runs `sleep 1` and then replaces itself with `exec sleep 60`; by the time
        // the owner is killed the live executable differs from the recorded hook path.
        // Recovery must still confirm it by pid, creation time and RWH_GROUP (08.02).
        var (status, _, recovered) = await CrashDuringHook(
            Stand.Shell("sleep 1; exec sleep 60", "ping -n 2 127.0.0.1 > NUL & ping -n 61 127.0.0.1 > NUL"), 2500);
        Cli.Check(recovered, "the next client starts recovery of the interrupted Run", "Recovering in rwh.log", Stand.RwhLog());
        Cli.Check(status.Code == 0 && (string?)status.Json?["state"] == "failed" && status.Json?["busy"]?.GetValue<bool>() == false,
            "recovery confirms and stops an interrupted hook whose live executable changed, then finalizes the attempt with an error (08.02)",
            "failed, exit 0, busy false", status);
        Cli.Check(status.Json?["run"]?.ToString() == "1" && Stand.Run()!["hook"] == null && Stand.Run()!["hookGroup"] == null,
            "the recovered Run keeps its number and its hook tree is stopped", "run 1, hook and hookGroup null", Snapshot(Stand.State));
        Cli.Check(Stand.Errors(Stand.Run()!).Contains("HOOK_OUTCOME_UNKNOWN"),
            "the interrupted hook is recorded as HOOK_OUTCOME_UNKNOWN", "HOOK_OUTCOME_UNKNOWN", string.Join(",", Stand.Errors(Stand.Run()!)));
        Cli.Check(!Stand.Exists(".rwh/runs/0001/args.json"), "the game was never launched", "no args.json", Snapshot(Stand.At(".rwh/runs/0001")));
        // If recovery refused ownership the hook process may still be alive; stop it so the
        // failing scenario does not leak a test process.
        int hookPid = Stand.Run()?["hook"]?["pid"]?.GetValue<int>() ?? -1;
        if (hookPid > 0) Cli.Kill(hookPid);
    }
}
