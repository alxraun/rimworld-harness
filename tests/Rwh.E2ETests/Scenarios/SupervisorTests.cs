// parents: @.frostline/graph/m-transport.xml, @.frostline/graph/s-supervisor.xml, @.frostline/graph/m-run-admission.xml, @.frostline/graph/m-run-lifecycle.xml, @.frostline/graph/m-recovery.xml, @.frostline/graph/s-sandbox.xml
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Rwh.E2ETests;

// Group B: Runs with the stand-in process inside the product sandbox. If the host
// cannot provide the sandbox the product answers SANDBOX_UNAVAILABLE and the
// scenario is reported as blocked — never as passed.
public static class SupervisorTests
{
    static string Core => "ludeon.rimworld";
    static string Runtime => "rwh.runtime";
    static string[] GameArgs => ["-savedatafolder=../AppData", "-Headless"];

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
        var sw = Stopwatch.StartNew();
        // The snapshot on disk is polled; one status call then gives the authoritative answer.
        bool finished = false;
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try { finished = !Stand.Busy(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (finished) break;
            await Task.Delay(50);
        }
        var last = await Cli.Raw(true, "", null, "status");
        if (finished) return last.Json!;
        Cli.Check(false, "Run finishes by itself", "busy false", last);
        return last.Json!;
    }

    // scenario: run/queue-limits
// summary: reject excess queue files and bytes, reclaim orphan frames, preserve independent host control
// requires: cli sandbox
// verifies: m-transport.encoding, m-transport.endpoints, s-sandbox.denials
    public static async Task QueueLimits()
    {
        await Cli.InitStand();
        Stand.Manifest(Stand.Yaml());
        await Cli.Call("run","--","delay=0");
        string root=".rwh/state/ipc/"+Stand.Run()!["group"];
        string game=root+"/game/";
        string stale=game+Guid.NewGuid().ToString("N");
        string[] remnants=[".c.lock",".s.lock",".c1.new",".claimed",".s2",".pending.new"];
        foreach(string suffix in remnants) Stand.Write(stale+suffix,"orphan");
        Stand.Write(game+"unrelated","keep");
        await Stand.WaitUntil("idle server removes abandoned files",
            ()=>remnants.All(s=>!Stand.Exists(stale+s)),5000);
        Cli.Equal("keep",Stand.Text(game+"unrelated"),"sweeper leaves unrelated names alone");

        if(!OperatingSystem.IsWindows())
        {
            string sentinel=Stand.ScenarioAt(Stand.WriteScenario("sentinel","untouched"));
            string fake=game+Guid.NewGuid().ToString("N");
            File.CreateSymbolicLink(Stand.At(fake+".pending"),sentinel);
            await Stand.WaitUntil("linked request discarded",()=>!Stand.Exists(fake+".pending") &&
                !Stand.Exists(fake+".claimed"),5000);
            string key=Stand.At(".rwh/state/"+Stand.Run()!["group"]+".keys");
            File.Move(key,key+".saved");
            try
            {
                File.CreateSymbolicLink(key,key+".saved");
                await Cli.Fail("IPC_ERROR","exec","1");
            }
            finally { File.Delete(key); File.Move(key+".saved",key); }
            Cli.Equal("untouched",File.ReadAllText(sentinel),"external file preserved");
        }

        string large=Stand.At(game+"large");
        using(var f=File.Create(large)) f.SetLength(64L*1024*1024);
        var full=await Cli.Fail("IPC_ERROR","exec","1");
        Cli.Check(full["message"]!.ToString().Contains("byte limit"),"byte budget enforced");
        var status=await Cli.Call("status");
        Cli.Equal("running",status["state"]?.ToString(),"host control survives game queue saturation");
        File.Delete(large);
        for(int n=0;n<32;n++) Directory.CreateDirectory(Stand.At(game+"dir"+n));
        for(int n=0;n<480;n++) Stand.Write(game+"extra"+n,"");
        full=await Cli.Fail("IPC_ERROR","exec","1");
        Cli.Check(full["message"]!.ToString().Contains("file limit"),"file budget enforced");
        for(int n=0;n<32;n++) Directory.Delete(Stand.At(game+"dir"+n));
        for(int n=0;n<480;n++) File.Delete(Stand.At(game+"extra"+n));
        Cli.Equal("true",(await Cli.Call("status"))["responsive"]?.ToJsonString(),"queue recovers after space is freed");
        await Cli.Call("stop");
    }

    // scenario: run/file-channel
// summary: two temporary roots, concurrent status, authenticated frames, output ordering and client loss
// requires: cli sandbox
// verifies: m-transport.crossing, m-transport.endpoints, m-transport.authentication, m-script-output.delivery
    public static async Task FileChannel()
    {
        // The runner isolates each scenario in a separate process.
        Cli.Project=Directory.CreateDirectory(Stand.At(new string('я',56))).FullName;
        string temp=OperatingSystem.IsWindows()?"TMP":"TMPDIR";
        string? previous=Environment.GetEnvironmentVariable(temp);
        try
        {
            Environment.SetEnvironmentVariable(temp,Directory.CreateDirectory(Stand.ScenarioAt("first")).FullName);
            await Cli.InitStand();
            Stand.Manifest(Stand.Yaml());
            Stand.Write(".rwh/state/ipc/obsolete/game/stale.pending","invalid");
            await Cli.Call("run","--","frames");
            Cli.Check(!Stand.Exists(".rwh/state/ipc/obsolete"),"stale queues removed at admission");
            Environment.SetEnvironmentVariable(temp,Directory.CreateDirectory(Stand.ScenarioAt("second")).FullName);
            string root=".rwh/state/ipc/"+Stand.Run()!["group"];
            string bad=root+"/host/"+Guid.NewGuid().ToString("N")+".pending";
            Stand.Write(bad,new string('x',100));
            await Stand.WaitUntil("unauthenticated frame discarded",()=>!Stand.Exists(bad),3000);
            var output=await Cli.Call("exec","1");
            foreach(int side in new[]{0,1})
                Cli.Equal(string.Concat(Enumerable.Range(0,32).Select(i=>$"рядок {2*i+side}\n")),
                    (string?)output[side==0?"stdout":"stderr"],"ordered Unicode output across multiple windows");
            var client=await Cli.Background("exec","2");
            try
            {
                await Stand.WaitUntil("second request accepted",()=>Stand.Exists(".rwh/runs/0001/connected"),5000);
                var status=await Cli.Call("status");
                Cli.Equal("true",status["responsive"]?.ToJsonString(),"control and game channels remain responsive");
            }
            finally { if(!client.Exited) client.Process.Kill(); await client.Result(); }
            await Stand.WaitUntil("Runtime detects killed client",()=>Stand.Exists(".rwh/runs/0001/disconnected"),5000);
            await Cli.Call("stop");
            await Stand.WaitUntil("queues removed after stop",()=>!Stand.Exists(root),3000);
        }
        finally { Environment.SetEnvironmentVariable(temp,previous); }
    }

    // ------------------------------------------------------------------ lifecycle
    // scenario: run/lifecycle
// summary: run → status → stop on a ready Run: fields, snapshot, args, logs, latest
// requires: cli sandbox
// verifies: m-run-admission.admission, m-run-lifecycle.prepare, m-run-lifecycle.watch, m-output.run, m-output.status, m-run-history.paths, m-game-process.log
    public static async Task RunLifecycle()
    {
        await Cli.InitStand();
        Stand.Manifest(Stand.Yaml());
        var run = await Cli.Call("run", "--", "delay=0");
        Cli.Equal("1", run["run"]?.ToString(), "first Run is numbered 1");
        Cli.Equal("running", (string?)run["state"], "run returns on readiness with state running");
        Cli.Equal("true", run["ready"]?.ToJsonString(), "run reports ready");
        Cli.Equal(".rwh/runs/0001/logs/Player.log", (string?)run["log"], "run points at this Run's Player.log");
        Cli.Check(run["exitCode"] == null && Stand.Text(".rwh/runs/0001/logs/Player.log").Contains("Stand-in started", StringComparison.Ordinal), "live Player.log of the Run exists; no exitCode while busy", run);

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
            ? ["RWH_CHANNEL", "RWH_TOKEN", "RWH_RUN", "RWH_DIRECTORY", "USERPROFILE", "TEMP", "TMP", "PATH", "SystemRoot", "COMSPEC"]
            : ["RWH_CHANNEL", "RWH_TOKEN", "RWH_RUN", "RWH_DIRECTORY", "HOME", "TMPDIR", "PATH"];
        Cli.Check(platformEnv.All(env.Contains), "game environment carries the protocol and platform variables", string.Join(",", platformEnv), env);
        Cli.Check(!env.Contains("RWH_STEAM_CONFIG_BASE64") && !env.Contains("RWH_STEAM_CONFIG_FILE") && !env.Contains("RWH_TEST_MARKER"), "host variables are not passed to the game", env);
        Cli.Check(snapshot["game"]!["pid"]!.GetValue<int>() > 0 && args["pid"]!.GetValue<int>() > 0, "args.json and run.json record process ids", "both > 0", $"{args["pid"]} / {snapshot["game"]!["pid"]}");
        Cli.Note($"recorded game identity pid {snapshot["game"]!["pid"]} path {snapshot["game"]!["path"]}; stand-in pid {args["pid"]}" +
            (OperatingSystem.IsWindows() ? " (AppContainer/Job)" : " (bwrap with --unshare-pid forks the game)"));

        var status = await Cli.Call("status");
        foreach (var (field, expected) in new[] { ("run", "1"), ("state", "\"running\""), ("busy", "true"), ("ready", "true"), ("responsive", "true"), ("execState", "\"idle\""), ("exitCode", "null"), ("log", "\".rwh/runs/0001/logs/Player.log\"") })
            Cli.Equal(expected, status[field]?.ToJsonString(), $"status during the Run: {field}");
        var started = DateTimeOffset.Parse((string)status["startedAt"]!);
        Cli.Check(started.Offset == TimeSpan.Zero && ((string)status["startedAt"]!).EndsWith('Z'), "startedAt is UTC RFC 3339", "…Z", status["startedAt"]);
        Cli.Check(!status.ContainsKey("runError"), "a healthy Run has no runError", status);
        var sub = await Cli.CallIn(Stand.At(".rwh/runs"), "status");
        Cli.Equal("1", sub["run"]?.ToString(), "status from a subdirectory resolves the same project");
        Cli.Check(Stand.Exists(".rwh/game/RimWorld/Mods/RwhRuntime/About/About.xml") && Stand.Text(".rwh/game/RimWorld/Mods/RwhRuntime/About/About.xml").Contains("rwh.runtime", StringComparison.Ordinal), "RWH Runtime is synchronized into working Mods");
        Cli.Equal("0001", Stand.LatestTarget(), ".rwh/runs/latest points at the accepted Run");

        var stop = await Cli.Call("stop");
        foreach (var (field, expected) in new[] { ("run", "1"), ("state", "\"finished\""), ("reason", "\"stopped\""), ("forced", "false"), ("exitCode", "0"), ("log", "\".rwh/runs/0001/logs/Player.log\"") })
            Cli.Equal(expected, stop[field]?.ToJsonString(), $"stop result: {field}");
        Cli.Check(!stop.ContainsKey("runError") && Stand.Text(".rwh/runs/0001/logs/Player.log").Contains("Stand-in stopped", StringComparison.Ordinal), "stop finalizes cleanly and the game wrote its whole log", stop);

        var after = await Cli.Call("status");
        foreach (var (field, expected) in new[] { ("state", "\"finished\""), ("busy", "false"), ("ready", "true"), ("responsive", "null"), ("execState", "null"), ("exitCode", "0") })
            Cli.Equal(expected, after[field]?.ToJsonString(), $"status after the Run: {field}");
        string rwhLog = Stand.RwhLog();
        Cli.Check(rwhLog.Contains("Accepted", StringComparison.Ordinal) && rwhLog.Contains("Ready", StringComparison.Ordinal) && rwhLog.Contains("Finalized stopped exitCode=0", StringComparison.Ordinal), "rwh.log records acceptance, readiness and finalization", rwhLog);
        Cli.Check(Directory.GetFiles(Stand.At(".rwh/state"), "*.keys").Length == 0, "Run credentials are removed after finalization");
        Cli.Check(File.Exists(Stand.At(".rwh/state/run.lock")), "run.lock file persists unlocked");
        var again = await Cli.Call("stop");
        Cli.Equal("\"alreadyIdle\"", again["reason"]?.ToJsonString(), "stop on a free stand reports alreadyIdle");

        // Plain mode names the observed stages on stderr and the log on stdout; --quiet keeps only the result.
        // delay=0 can finish before the plain-output stage observer starts, so a nonzero
        // delay keeps the starting phase observable and the per-stage stderr check stable.
        var plainRun = await Cli.Plain("run", "--", "delay=500");
        string[] stages = plainRun.Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Cli.Check(plainRun.Code == 0 && plainRun.Stdout.Contains("✓ Run #2 ready", StringComparison.Ordinal) && plainRun.Stdout.Contains("Player log", StringComparison.Ordinal) && plainRun.Stdout.Contains(".rwh/runs/0002/logs/Player.log", StringComparison.Ordinal),
            "plain run prints readiness with the Player log path", "✓ Run #2 ready + Player log", plainRun);
        Cli.Check(stages.Length > 0 && stages.All(l => l.StartsWith("• Run #2 ", StringComparison.Ordinal)) && stages.Any(l => l.Contains("starting game", StringComparison.Ordinal) || l.Contains("waiting for readiness", StringComparison.Ordinal)),
            "plain run prints one stderr line per observed stage and nothing else", "only '• Run #2 …' lines incl. starting/ready wait", plainRun.Stderr);
        var quietStop = await Cli.Plain("-q", "stop");
        Cli.Check(quietStop.Code == 0 && quietStop.Stdout.Contains("✓ Run #2 stopped", StringComparison.Ordinal) && quietStop.Stderr.Length == 0,
            "plain --quiet stop prints only the result", "empty stderr", quietStop);
    }

    // ------------------------------------------------------------------ readiness timeout
    // scenario: run/ready-timeout
// summary: RUN_TIMEOUT ends the client wait only; later status confirms readiness
// requires: cli sandbox
// serial: asserts a wall-clock window
// verifies: m-run-lifecycle.watch, m-readiness.probe, m-output.run
    public static async Task RunReadyTimeout()
    {
        await Cli.InitStand();
        Stand.Manifest(Stand.Yaml(timeouts: "  run: 1\n"));
        var sw = Stopwatch.StartNew();
        var run = await Cli.Fail("RUN_TIMEOUT", "run", "--", "delay=2000");
        sw.Stop();
        Cli.Check(sw.ElapsedMilliseconds is >= 900 and <= 6000, "RUN_TIMEOUT is reported at timeouts.run after the process started", "1–6 s", $"{sw.ElapsedMilliseconds} ms");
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
    // scenario: run/early-exit
// summary: exit before readiness is GAME_EXITED_BEFORE_READY with the exit code
// requires: cli sandbox
// verifies: m-run-state.result, m-run-lifecycle.finalize
    public static async Task RunEarlyExit()
    {
        await Cli.InitStand();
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

    // scenario: run/exit-code
// summary: nonzero exit after readiness is finished with that exitCode
// requires: cli sandbox
// verifies: m-run-state.result, s-supervisor.outcomes
    public static async Task RunExitCode()
    {
        await Cli.InitStand();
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
    // scenario: run/afterstop-error
// summary: afterStop error fails the Run, every afterStop runs, status exits 0
// requires: cli sandbox
// verifies: m-run-lifecycle.finalize, s-supervisor.outcomes, m-output.stop
    public static async Task RunAfterStopError()
    {
        await Cli.InitStand();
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
    // scenario: run/competing
// summary: two concurrent runs: one accepted, one STAND_BUSY with activeRun
// requires: cli sandbox
// verifies: s-supervisor.exclusion, s-supervisor.race, m-run-admission.admission
    public static async Task RunCompeting()
    {
        await Cli.InitStand();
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
    // scenario: run/beforerun-error
// summary: beforeRun failure keeps logs, skips launch, later hooks and afterStop
// requires: cli sandbox
// verifies: s-supervisor.race, m-run-lifecycle.prepare
    public static async Task RunBeforeRunError()
    {
        await Cli.InitStand();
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
    // scenario: run/stop-phases
// summary: stop during preparing, starting, running and after finalization; repeated stop
// requires: cli sandbox
// verifies: m-run-lifecycle.stop, s-supervisor.race, m-output.stop, m-run-state.result
    public static async Task RunStopPhases()
    {
        await Cli.InitStand();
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
        string terminal = File.ReadAllText(Stand.State);
        var stop4 = await Cli.Call("stop");
        Cli.Equal("\"alreadyIdle\"", stop4["reason"]?.ToJsonString(), "stop after finalization is alreadyIdle");
        Cli.Equal("3", stop4["run"]?.ToString(), "alreadyIdle keeps the last Run number");
        Cli.Equal(terminal, File.ReadAllText(Stand.State), "a late stop leaves the terminal snapshot unchanged");
    }

    // ------------------------------------------------------------------ supervisor crash and recovery
    // scenario: run/kill-rwhs
// summary: SIGKILL to the supervisor: next status recovers the same Run, exec and stop work
// requires: cli sandbox
// verifies: m-recovery.claim, m-recovery.resume, m-recovery.fault-injection
    public static async Task RunKillRwhs()
    {
        await Cli.InitStand();
        Stand.Manifest(Stand.Yaml());
        var client = await Cli.Background("run");
        await Stand.WaitReady();
        var identity = Stand.Run();
        int owner = identity?["owner"]?.GetValue<int>() ?? -1;
        int game = identity?["game"]?["pid"]?.GetValue<int>() ?? -1;
        Cli.Check(owner > 0 && game > 0, "run records owner and game identity", "owner>0 and game.pid>0", identity);
        Cli.KillProcessOnly(owner);
        Cli.Note(OperatingSystem.IsWindows()
            ? $"Process.Kill sent to supervisor pid {owner}; recorded game identity pid {game} (AppContainer/Job Object)"
            : $"SIGKILL sent to supervisor pid {owner}; recorded game identity pid {game} (bwrap wrapper), stand-in runs in a PID namespace so liveness is proven by the next status probe");
        var status = await Cli.Call("status");
        foreach (var (field, expected) in new[] { ("run", "1"), ("state", "\"running\""), ("busy", "true"), ("ready", "true"), ("responsive", "true"), ("execState", "\"idle\"") })
            Cli.Equal(expected, status[field]?.ToJsonString(), $"status after supervisor crash: {field}");
        Cli.Check(Stand.Run()!["owner"]!.GetValue<int>() != owner && Stand.Run()!["owner"]!.GetValue<int>() > 0, "a replacement supervisor owns the same Run", owner, Stand.Run());
        Cli.Check(Stand.RwhLog().Contains("Recovering", StringComparison.Ordinal), "rwh.log records the recovery", Stand.RwhLog());
        // exec in the recovered session is verified on the game stand: game/recovery.
        var clientResult = await client.Result();
        Cli.Note($"original run client ended with exit {clientResult.Code}: {clientResult.Stdout.Trim()}{clientResult.Stderr.Trim()}");
        var stop = await Cli.Call("stop");
        foreach (var (field, expected) in new[] { ("run", "1"), ("state", "\"finished\""), ("reason", "\"stopped\""), ("forced", "false") })
            Cli.Equal(expected, stop[field]?.ToJsonString(), $"stop after recovery: {field}");
        // m-recovery.resume: "On proven exit resume finalization with null unknown exitCode" — after a supervisor
        // crash the reattached game's ExitCode is unreadable on Unix (src/Rwh/Supervisor/RunState.cs: Identity.ExitCode),
        // so the recorded exitCode is null or the real code, never an invented value.
        Cli.Check(stop["exitCode"] == null || stop["exitCode"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<int>(out _),
            "stop after recovery: exitCode is null or the real code", "null or integer", stop["exitCode"]);
        Cli.Check(!Stand.RwhLog().Contains("IPC_ERROR", StringComparison.Ordinal) && !Stand.RwhLog().Contains("Exception", StringComparison.Ordinal),
            "recovery finalization logs no IPC_ERROR or exception", "clean rwh.log", Stand.RwhLog());
        Cli.Equal("1", Stand.RunNumbers().Length.ToString(), "recovery does not allocate a new Run");
        Cli.Equal("1", (Stand.RwhLog().Split("Accepted").Length - 1).ToString(), "recovery does not repeat preparation");
    }

    // ------------------------------------------------------------------ forced stop when shutdown is ignored
    // scenario: run/ignore-shutdown
// summary: ignored shutdown forces termination at timeouts.stop with forced true
// requires: cli sandbox
// serial: asserts a wall-clock window
// verifies: m-run-lifecycle.stop, m-game-process.session
    public static async Task RunIgnoreShutdown()
    {
        await Cli.InitStand();
        Stand.Manifest(Stand.Yaml(timeouts: "  stop: 1\n"));
        var run = await Cli.Call("run", "--", "ignore", "selfexit=60000");
        Cli.Equal("true", run["ready"]?.ToJsonString(), "Run becomes ready");
        var sw = Stopwatch.StartNew();
        var stop = await Cli.Call("stop");
        sw.Stop();
        Cli.Equal("true", stop["forced"]?.ToJsonString(), "stop forces termination at timeouts.stop");
        Cli.Check(sw.ElapsedMilliseconds is >= 900 and <= 12000, "forced stop happens after the 1 s graceful limit", "0.9–12 s", $"{sw.ElapsedMilliseconds} ms");
        var exit = stop["exitCode"]?.ToString();
        Cli.Check(stop["exitCode"] != null && stop["exitCode"]!.GetValue<int>() != 0, "a forced kill is not reported as exit 0", "nonzero exitCode", exit);
        Cli.Equal("\"stopped\"", stop["reason"]?.ToJsonString(), "reason stays stopped");
        Cli.Equal("finished", (string?)stop["state"], "forced stop after readiness with clean hooks is finished");
        Cli.Note($"forced exit code observed: {exit}");
    }

    // ------------------------------------------------------------------ unresponsive game thread
    // scenario: run/unresponsive
// summary: unresponsive game thread: responsive false, execState null, stop works
// requires: cli sandbox
// verifies: m-run-state.observation, m-output.status, m-runtime-client.availability
    public static async Task RunUnresponsive()
    {
        await Cli.InitStand();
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

    // ------------------------------------------------------------------ malformed probe response
    // scenario: run/bad-probe
// summary: incomplete IPC error to a probe: status shows unresponsive, no crash, stop works
// requires: cli sandbox
// verifies: m-runtime-client.availability, m-output.status, m-run-lifecycle.stop
    public static async Task RunBadProbe()
    {
        await Cli.InitStand();
        Stand.Manifest(Stand.Yaml());
        var run = await Cli.Call("run", "--", "badprobe");
        Cli.Equal("true", run["ready"]?.ToJsonString(), "Run becomes ready");
        var status = await Cli.Call("status");
        Cli.Equal("false", status["responsive"]?.ToJsonString(), "an incomplete error frame reports responsive false");
        Cli.Equal("null", status["execState"]?.ToJsonString(), "execState stays null on a malformed probe answer");
        Cli.Equal("\"running\"", status["state"]?.ToJsonString(), "status survives the malformed frame");
        Cli.Equal("true", status["busy"]?.ToJsonString(), "the stand stays busy");
        Cli.Check(!status.ContainsKey("runError") && !status.ContainsKey("warnings"), "the malformed probe adds no runError or warnings", status);
        var stop = await Cli.Call("stop");
        Cli.Equal("\"finished\"", stop["state"]?.ToJsonString(), "graceful stop still works after a malformed probe");
        Cli.Equal("\"stopped\"", stop["reason"]?.ToJsonString(), "stop is graceful, not forced");
        Cli.Equal("false", stop["forced"]?.ToJsonString(), "no forced kill was needed");
        Cli.Equal("0", stop["exitCode"]?.ToJsonString(), "game exits through the protocol channel");
    }

    // ------------------------------------------------------------------ hooks on the host, outside the sandbox
    // scenario: run/hooks
// summary: hooks in project root on the host, env without Steam secret, output in rwh.log, hook timeout
// requires: cli sandbox
// serial: asserts the hook limit against wall-clock time
// verifies: m-hooks.shell, m-hooks.progress, m-hooks.timeout, m-steamcmd.secrecy
    public static async Task RunHooks()
    {
        await Cli.InitStand();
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
    // scenario: isolation/secrets
// summary: Steam secret and host variables absent from game env, hooks, stand files and CLI output
// requires: cli sandbox
// verifies: s-sandbox.boundary, m-steamcmd.secrecy, m-steamcmd.verify-secret
    public static async Task IsolationSecrets()
    {
        await Cli.InitStand();
        string secret = "checks-secret-" + Guid.NewGuid().ToString("N");
        string marker = "checks-marker-" + Guid.NewGuid().ToString("N");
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
    // scenario: isolation/access
// summary: control file, project, state and previous Runs hidden; Temp redirected and persistent
// requires: cli sandbox
// verifies: s-sandbox.denials, s-sandbox.environment
    public static async Task IsolationAccess()
    {
        await Cli.InitStand();
        // init's own manifest has no game section; a display would render the stand-in.
        Stand.Manifest(Stand.Yaml());
        Stand.WriteScenario("control.txt", "control-content");
        string control = Stand.ScenarioAt("control.txt");
        string tempMarker = Stand.Write(".rwh/game/AppData/Temp/persist.txt", "temp");
        string args1 = $"control={control} project={Stand.Project}";
        var run = await Cli.Call("run", "--", args1);
        Cli.Equal("true", run["ready"]?.ToJsonString(), "first Run becomes ready");
        if (OperatingSystem.IsLinux())
        {
            string group = (string)Stand.Run()!["group"]!;
            foreach(string endpoint in new[]{"host","game"})
            {
                string path=Stand.At(".rwh/state/ipc/"+group+"/"+endpoint);
                Cli.Equal("700", Convert.ToString((int)File.GetUnixFileMode(path), 8),
                    endpoint+" channel is owner-only");
            }
        }
        else Cli.Note("owner-only channel directory permissions are checked on Linux only");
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
        Cli.Note($"stand-in latestIsOwn={access["latestIsOwn"]} compares path strings (/artifacts vs /game/RimWorld/.rwh/runs/latest are the same directory) — informational");
        Cli.Check(Stand.Exists(".rwh/game/AppData/Temp/stand-in"), "Temp is writable by the game");
        // Temp persists across runs and init, disappears after reset.
        await Cli.InitStand();
        Cli.Check(Stand.Exists(".rwh/game/AppData/Temp/persist.txt") && Stand.Exists(".rwh/game/AppData/Temp/stand-in"), "Temp survives init and runs");
        var second = await Cli.Call("run", "--", $"previous={Stand.At(".rwh/runs/0001")} project={Stand.Project}");
        Cli.Equal("2", second["run"]?.ToString(), "second Run is numbered 2");
        await Cli.Call("stop");
        var access2 = Stand.Access()!;
        Cli.Check(access2["previousExists"]!.GetValue<bool>() == false && access2["latest"]!.GetValue<bool>() == true, "previous Runs are not visible; latest resolves inside the game", access2);
        await Cli.Call("reset", "--yes");
        Cli.Check(!Stand.Exists(".rwh/game/AppData/Temp/persist.txt") && Stand.Exists(".rwh/game/AppData/Temp"), "reset removes Temp content and recreates Temp");
    }

    // ------------------------------------------------------------------ game-written staging links
    // scenario: isolation/staging-links
// summary: a game-written .rwh/game/Previous or Incoming link is refused by init
// requires: cli sandbox
// verifies: m-mod-sync.safety, s-sandbox.denials
    public static async Task IsolationStagingLinks()
    {
        await Cli.InitStand();
        Stand.Manifest(Stand.Yaml());
        await Cli.Call("run", "--", "delay=0");
        await Cli.Call("stop");
        string target = Stand.ScenarioAt("outside-target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "keep.txt"), "outside");
        string previous = Stand.At(".rwh/game/Previous");
        Cli.Check(!Directory.Exists(previous) && !File.Exists(previous),
            "the Run leaves no Previous staging directory", "absent", Stand.SnapshotDirectory(Stand.At(".rwh/game")));
        // The game owns .rwh/game, so it can leave a link there (08.17, 08.20).
        Stand.LinkDirectory(previous, target);
        var refusedPrevious = await Cli.Fail("SOURCE_UNAVAILABLE", "init", "--game-path", Cli.Install);
        Cli.Check(((string?)refusedPrevious["message"])!.Contains("Previous", StringComparison.Ordinal),
            "init refuses a linked .rwh/game/Previous (B1; 08.17)", "message names .rwh/game/Previous", refusedPrevious["message"]);
        Cli.Check(File.ReadAllText(Path.Combine(target, "keep.txt")) == "outside" && Directory.Exists(target),
            "the linked target outside the project is untouched", "keep.txt unchanged", Stand.SnapshotDirectory(target));
        Cli.Check(Stand.Exists(".rwh/game/RimWorld/Version.txt"),
            "the working installation is intact after the refusal", "installation intact", Stand.SnapshotDirectory(Stand.At(".rwh/game")));
        if (Directory.Exists(previous)) Directory.Delete(previous); else File.Delete(previous);

        string incoming = Stand.At(".rwh/game/Incoming");
        Stand.LinkDirectory(incoming, target);
        var refusedIncoming = await Cli.Fail("SOURCE_UNAVAILABLE", "init", "--game-path", Cli.Install);
        Cli.Check(((string?)refusedIncoming["message"])!.Contains("Incoming", StringComparison.Ordinal),
            "init refuses a linked .rwh/game/Incoming (B1; 08.17)", "message names .rwh/game/Incoming", refusedIncoming["message"]);
        Cli.Check(File.ReadAllText(Path.Combine(target, "keep.txt")) == "outside",
            "the linked target is still untouched", "keep.txt unchanged", Stand.SnapshotDirectory(target));
    }

    // ------------------------------------------------------------------ sandbox refusal never starts an unprotected game
    // scenario: isolation/refusal
// summary: missing sandbox mechanism: SANDBOX_UNAVAILABLE, no Run, no game process
// requires: cli sandbox
// verifies: s-sandbox.refusal, s-sandbox.failure, m-linux-sandbox.boundaries
    public static async Task IsolationRefusal()
    {
        await Cli.InitStand();
        Stand.Manifest(Stand.Yaml());
        if (OperatingSystem.IsWindows()) { Cli.Skip("sandbox mechanism refusal is not simulated on Windows (AppContainer profile cannot be hidden without admin)"); return; }
        if (OperatingSystem.IsMacOS()) { Cli.Skip("sandbox mechanism refusal is simulated by hiding setsid on PATH (a Linux-only launcher); the macOS mechanism is sandbox-exec at an absolute path and cannot be hidden this way"); return; }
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
    // scenario: isolation/display-refusal
// summary: missing X/Wayland sockets and unsupported DISPLAY: SANDBOX_UNAVAILABLE without a game
// requires: cli sandbox
// verifies: m-linux-sandbox.mounts, s-sandbox.failure
    public static async Task IsolationDisplayRefusal()
    {
        await Cli.InitStand();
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
                "none of the display refusals created a game process", "no args.json", Stand.SnapshotDirectory(Stand.At(".rwh/runs")));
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
        // 1000 ms after the stand-in's own signal leaves the owner time to confirm readiness
        // under load: 300 ms was occasionally too tight on busy parallel lanes
        // (GAME_EXITED_BEFORE_READY on a run that must succeed).
        await Cli.Call("run", "--", "selfexit=1000", "exit=0");
        await WaitFinished();
    }

    // scenario: history/rotation
// summary: runs.keep 5, 0 and 2; failed preparations rotate too; latest pointer
// requires: cli sandbox
// verifies: m-run-history.rotation, m-run-history.latest, m-run-history.number
    public static async Task HistoryRotation()
    {
        await Cli.InitStand();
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
    // scenario: mods/order
// summary: MOD_LIST_MISMATCH keeps the session, expected/actual mods, --without, --with, exclude
// requires: cli sandbox
// verifies: m-mod-resolution.overrides, m-mod-sync.identity, m-mod-sync.completion, m-local-source.filters
    public static async Task ModsOrder()
    {
        await Cli.InitStand();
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

    // scenario: mods/filters
// summary: include selects local mod files, exclude takes priority, narrowing the selection removes stale files
// requires: cli sandbox
// verifies: m-local-source.filters, m-local-source.links, m-local-source.verify-local, m-configuration.sources
    public static async Task ModsFilters()
    {
        Stand.LocalMod("author.local", ".");
        await Cli.InitStand();
        const string copy = ".rwh/game/RimWorld/Mods/author.local/";
        void Select(string patterns) => Stand.Manifest(Stand.Yaml(
            mods: $"  author.local:\n    path: .\n    include: [{patterns}]\n    exclude: ['**/private/']\n",
            profiles: "  default: [author.local]\n"));

        Select("Defs/");
        var missing = await Cli.Fail("MOD_NOT_FOUND", "run");
        Cli.Check(missing["message"]!.ToString().Contains("About/About.xml"), "filters must admit the mod metadata");

        string[] keep = ["Assemblies/Mod.dll", "1.7/Defs/root.xml", "1.7/Defs/sub/nested.xml",
            "Textures/ui/icon.png", "LoadFolders.xml"];
        string[] omit = [".env", "Source/Mod.cs", "Assemblies/Mod.pdb", "Assemblies/sub/Other.dll", "Data",
            "1.7/Defs/skipped.txt", "1.7/Defs/private/skip.xml", "Textures/private/file.txt",
            "Textures/.git/config", "Textures/.rwh/state/run.json"];
        foreach (string path in keep.Concat(omit)) Stand.Write(path, path);
        Stand.Write(".gitignore", "Assemblies/\n");
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Stand.At("Textures/secret"), "../.env");
            File.CreateSymbolicLink(Stand.At("Textures/alias"), "ui/icon.png");
            File.CreateSymbolicLink(Stand.At("Source/broken"), "missing");
        }

        Select("About/, 'Assemblies/*.dll', '1.*/Defs/**/*.xml', Textures/, LoadFolders.xml, Data/");
        await Cli.Call("run");
        await Cli.Call("stop");
        foreach (string path in keep) Cli.Equal(path, Stand.Text(copy + path), $"included {path}");
        foreach (string path in omit) Cli.Check(!Stand.Exists(copy + path), $"omitted {path}");
        Cli.Check(!Stand.Exists(copy + "Source") && !Stand.Exists(copy + "rwh.yaml"), "unselected project paths stay on the host");
        if (!OperatingSystem.IsWindows())
        {
            Cli.Check(!Stand.Exists(copy + "Textures/secret"), "an included link cannot expose an unselected file");
            Cli.Equal("Textures/ui/icon.png", Stand.Text(copy + "Textures/alias"), "an included internal link copies its target");
        }

        Select("About/About.xml, '1.*/Defs/*.xml'");
        await Cli.Call("run");
        await Cli.Call("stop");
        Cli.Check(Stand.Exists(copy + "1.7/Defs/root.xml") && !Stand.Exists(copy + "1.7/Defs/sub") &&
            !Stand.Exists(copy + "Textures") && !Stand.Exists(copy + "LoadFolders.xml"),
            "narrowing include removes stale files and trees");
    }

    // ------------------------------------------------------------------ game arguments
    // scenario: run/args
// summary: game.args then -- arguments in order, -savedatafolder first, sandbox cwd
// requires: cli sandbox
// verifies: m-commands.arguments, s-sandbox.environment
    public static async Task RunArgs()
    {
        await Cli.InitStand();
        // The first game argument is arbitrary to the ordering under test.
        const string first = "-Headless";
        Stand.Manifest(Stand.Yaml(game: $"  args:\n    - {first}\n    - delay=0\n"));
        var run = await Cli.Call("run", "--", "extra arg", "-quicktest", "-ping");
        Cli.Equal("true", run["ready"]?.ToJsonString(), "Run becomes ready");
        var args = Stand.Args();
        Cli.Equal($"-savedatafolder=../AppData|{first}|delay=0|extra arg|-quicktest|-ping", string.Join('|', args["args"]!.AsArray().Select(a => (string?)a)), "game.args then literal -- arguments in order, savedatafolder first");
        Cli.Note($"recorded game identity pid {Stand.Run()!["game"]!["pid"]}; stand-in pid {args["pid"]}");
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
    // scenario: run/interrupt
// summary: Ctrl+C: run exits 130 with INTERRUPTED and the accepted Run continues
// requires: cli sandbox
// serial: signals a process by pid
// verifies: m-output.exit, m-messages.cancel
    public static async Task RunInterrupt()
    {
        await Cli.InitStand();
        Stand.Manifest(Stand.Yaml());
        if (OperatingSystem.IsWindows()) { Cli.Skip("Ctrl+C checks need a console control event and run on Linux only"); return; }
        using var process = Cli.Interruptible(Stand.Project, "--json", "run", "--", "delay=3000");
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        // Interrupt only an accepted Run: run.json exists from admission on. A refusal to run
        // at all (no sandbox mechanism) blocks the scenario instead of timing out.
        await Stand.WaitUntil("run.json exists (Run accepted)", () =>
        {
            if (process.HasExited && stdout.IsCompleted)
            {
                string text = stdout.Result;
                if (Cli.SandboxUnavailable(new CallResult(process.ExitCode, text, "", null, "run", Stand.Project)) is { } message) throw new BlockedException(message);
            }
            return Stand.Run() != null;
        }, 15000, 20);
        bool exited = false;
        // A heavily loaded host may delay the CLI's signal handler; repeat the signal while it waits.
        for (int attempt = 0; attempt < 20 && !exited; attempt++) { Cli.Signal(process.Id, "INT"); exited = process.WaitForExit(500); }
        string text = await stdout;
        Cli.Check(exited && process.ExitCode == 130 && (string?)JsonNode.Parse(text.Trim())?["error"] == "INTERRUPTED", "Ctrl+C during run exits 130 with INTERRUPTED", "130 INTERRUPTED", $"exit {process.ExitCode}: {text}");
        var status = await Cli.Call("status");
        Cli.Equal("true", status["busy"]?.ToJsonString(), "the accepted Run continues after the client is interrupted");
        var ready = await Stand.WaitReady();
        Cli.Equal("running", (string?)ready["state"], "the interrupted client's Run reaches readiness");
        await Cli.Call("stop");
        var stopped = await Cli.Call("status");
        Cli.Equal("false", stopped["busy"]?.ToJsonString(), "the stand is free after stop");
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
        await Cli.InitStand();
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

    // scenario: run/stop-recovery
// summary: stop saved during beforeRun survives an owner crash; recovery records HOOK_OUTCOME_UNKNOWN and finalizes failed
// requires: cli sandbox
// serial: kills the owner inside a narrow window after stopAt
// verifies: m-recovery.claim, m-recovery.interrupted, m-recovery.hooks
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
    // the stand-in ignores shutdown, so the owner must be killed while the Run is still running.
    // scenario: run/stop-recovery-live
// summary: stop saved during a live Run survives an owner crash and recovery finishes stopped
// requires: cli sandbox
// serial: kills the owner inside a narrow window after stopAt
// verifies: m-recovery.claim, m-recovery.resume
    public static async Task RunStopRecoveryLive()
    {
        await Cli.InitStand();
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
        await Cli.InitStand();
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

    // scenario: run/hook-identity
// summary: recovery confirms an interrupted hook whose shell exec'd its command instead of staying busy
// requires: cli sandbox
// serial: kills the owner after a timed hook
// verifies: m-recovery.hooks, m-recovery.fault-injection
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
