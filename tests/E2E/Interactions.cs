// parents: @.frostline/graph/s-runtime.xml, @.frostline/graph/ss-computer-use.xml, @.frostline/graph/m-dpa.xml, @.frostline/graph/m-adaptation.xml, @.frostline/graph/m-readiness.xml, @.frostline/graph/m-hooks.xml, @.frostline/graph/m-development.xml
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;

namespace E2E;

// Real-game scenarios (group C). Each one gets a fresh project whose stand is a
// CoW copy of one shared `init` of the real installation made once per session
// (≈0.9 GB; a copy per scenario is not affordable). Every scenario drives the
// product through the CLI only and ends by reading the Run's Player.log and
// rwh.log itself for the markers it expects (log-driven rule, TASK-BRIEF §8):
// known-benign engine lines are listed as notes, anything else is a failure.
public static partial class Scenarios
{
    const string HarmonyId = "brrainz.harmony", DpaId = "dubwise.dubsperformanceanalyzer.steam";

    static class Game
    {
        public static string Mode => Environment.GetEnvironmentVariable("E2E_GAME_MODE") ?? "headless";
        public static bool Rendering => Mode is "visible" or "nowindow";
        public static string[] ModeArgs => Mode switch { "visible" => [], "nowindow" => ["-NoWindow"], _ => ["-Headless"] };
        public static string TestMod => Path.Combine(Cli.Root, "tests", "TestMod");
        static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // Defaults: the Steam Workshop copy of brrainz.harmony and a local DPA copy; both overridable by environment.
        public static string Harmony => Environment.GetEnvironmentVariable("RWH_E2E_HARMONY") is { Length: > 0 } h ? h : Path.Combine(Home, ".local/share/Steam/steamapps/workshop/content/294100/2009463077");
        public static string Dpa => Environment.GetEnvironmentVariable("RWH_E2E_DPA") is { Length: > 0 } d ? d : Path.Combine(Cli.Root, ".work", "runtime", "DPA");
        public static bool DpaAvailable => Directory.Exists(Path.Combine(Dpa, "About")) && Directory.Exists(Harmony);
        static string Shared => Path.Combine(Path.GetDirectoryName(Cli.ScenarioDir.TrimEnd('/', '\\'))!, "_shared");

        // The superset manifest: the test mod always, Harmony + DPA in the `profiling` profile.
        public static string Manifest(string? testModPath = null) => $"""
            mods:
              rwh.test:
                path: {testModPath ?? TestMod}
                exclude: [obj/, bin/]
              {HarmonyId}:
                path: {Harmony}
              {DpaId}:
                path: {Dpa}
            profiles:
              default: [rwh.test]
              profiling: [{HarmonyId}, {DpaId}, rwh.test]
            timeouts:
              run: 180
              exec: 60
              stop: 15
              hook: 120

            """;

        // Fresh project on a copy of the shared stand (built by `rwh init --game-path` on first use).
        public static void Mount(string? manifest = null)
        {
            string shared = Shared;
            if (!File.Exists(Path.Combine(shared, ".rwh", "game", "RimWorld", "Version.txt")))
            {
                Directory.CreateDirectory(shared);
                File.WriteAllText(Path.Combine(shared, "rwh.yaml"), Manifest());
                var init = Cli.Raw(true, "", shared, "init", "--game-path", Cli.GamePath!).GetAwaiter().GetResult();
                Cli.Require(init.Code == 0 && init.Json?["error"] == null, "shared stand: rwh init --game-path copies the real installation", "exit 0", init);
                Cli.Note($"shared stand {shared}: source={init.Json?["source"]} version={init.Json?["version"]}");
            }
            CopyTree(shared, Cli.Project);
            foreach (var d in new[] { ".rwh/state", ".rwh/runs" })
            {
                string p = Path.Combine(Cli.Project, d);
                if (Directory.Exists(p)) Directory.Delete(p, true);
            }
            string appdata = Path.Combine(Cli.Project, ".rwh", "game", "AppData");
            if (!OperatingSystem.IsWindows()) foreach (string d in Directory.GetDirectories(appdata, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length)) File.SetUnixFileMode(d, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (string e in Directory.GetFileSystemEntries(appdata)) { if (Directory.Exists(e)) Directory.Delete(e, true); else File.Delete(e); }
            File.WriteAllText(Path.Combine(Cli.Project, "rwh.yaml"), manifest ?? Manifest());
        }

        static void CopyTree(string from, string to)
        {
            if (!OperatingSystem.IsWindows())
            {
                foreach (string options in new[] { "-a --reflink=auto", "-a" })
                {
                    int code = Shell("cp", $"{options} " + Stand.Q(from + "/.") + " " + Stand.Q(to + "/"));
                    if (code == 0) return;
                }
            }
            static void Recurse(string src, string dst)
            {
                Directory.CreateDirectory(dst);
                foreach (string f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)));
                foreach (string d in Directory.GetDirectories(src)) Recurse(d, Path.Combine(dst, Path.GetFileName(d)));
            }
            Recurse(from, to);
        }

        public static int Shell(string command, string arguments)
        {
            var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("-c"); start.ArgumentList.Add($"{command} {arguments}");
            using var p = Process.Start(start)!;
            string err = p.StandardError.ReadToEnd(); p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0) Cli.Note($"{command} exit {p.ExitCode}: {Cli.Truncate(err.Trim(), 300)}");
            return p.ExitCode;
        }

        // Runs `dotnet` (offline, no build servers) and returns exit code with tail of output.
        public static int Dotnet(string arguments, string cwd, out string output)
        {
            var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = cwd };
            foreach (string a in arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries)) start.ArgumentList.Add(a);
            using var p = Process.Start(start)!;
            string o = p.StandardOutput.ReadToEnd(), e = p.StandardError.ReadToEnd(); p.WaitForExit();
            output = string.Join('\n', (o + e).Split('\n').Where(l => l.Trim().Length > 0).TakeLast(8));
            return p.ExitCode;
        }

        public static string Quote(string code) => "\"" + code.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        public static Task<JsonObject> Run(string profile = "default", params string[] gameArgs)
        {
            string[] all = ["run", "--profile", profile, "--", .. ModeArgs, .. gameArgs];
            return Cli.Call(all);
        }
        public static Task<JsonObject> Exec(string code, int timeout = 60) => Cli.Call("exec", "--timeout", timeout.ToString(), code);
        public static async Task<string> Out(string code, int timeout = 60) => (string?)(await Exec(code, timeout))["stdout"] ?? "";
        public static Task<JsonObject> ExecFail(string error, string code, int timeout = 60) => Cli.Fail(error, "exec", "--timeout", timeout.ToString(), code);
        public static long Number2(JsonNode? n) => n?.GetValue<long>() ?? -1;
        public static long Number(JsonObject r) => r["run"]?.GetValue<long>() ?? -1;
        public static string RunLog(long run) => $".rwh/runs/{run:D4}/logs/Player.log";

        // A -quicktest colony loads asynchronously after readiness; poll the game until it plays.
        public static async Task<bool> WaitPlaying(int timeoutMs = 180_000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                var status = await Stand.Status();
                if ((string?)status["execState"] is null or "idle" && (string?)status["state"] == "running")
                {
                    var r = await Game.Exec("Console.WriteLine(Current.ProgramState);", 20);
                    if (Game.Out2(r) == "Playing\n") { Cli.Check(true, "quicktest colony reaches Playing"); return true; }
                }
                await Task.Delay(500);
            }
            Cli.Check(false, "quicktest colony reaches Playing", "Playing", $"timeout {timeoutMs} ms"); return false;
        }
        // Console.WriteLine inside the game uses the OS newline; compare content, not the OS line ending.
        public static string Norm(string text) => text.Replace("\r\n", "\n");
        public static string Out2(JsonObject r) => Norm((string?)r["stdout"] ?? "");
        // Last non-empty stdout line: used when a script prints diagnostics before its result line.
        public static string Last(JsonObject r) => Out2(r).Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";

        public static async Task<bool> WaitExecIdle(int timeoutMs = 30_000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if ((string?)(await Stand.Status())["execState"] == "idle") return true;
                await Task.Delay(150);
            }
            return false;
        }

        public static string ShellTail(string relativeLog)
        {
            string text = Stand.Text(relativeLog);
            return "last lines: " + Cli.Truncate(string.Join(" / ", text.Split('\n').Where(l => l.Trim().Length > 0).TakeLast(3).Select(l => l.Trim())), 300);
        }

        // Log-driven rule: read this Run's Player.log/rwh.log and list every error line.
        static readonly string[] Benign = ["SteamAPI", "S_API", "steamclient", "Stub!", "dlopen", "with error", "Failed to load module", "Persistent allocation"];

        public static List<string> Audit(long run, params string[] expectedMarkers)
        {
            string player = Stand.Text(Game.RunLog(run)), rwh = Stand.Text($".rwh/runs/{run:D4}/logs/rwh.log");
            var lines = player.Split('\n').Select(l => l.Trim()).Where(l => Regex.IsMatch(l, @"\bERROR\b|\bException\b|\bFatal\b")).ToList();
            var errors = lines.Where(l => !Benign.Any(b => l.Contains(b, StringComparison.Ordinal))).ToList();
            foreach (string l in errors) Cli.Note("Player.log error line: " + Cli.Truncate(l, 260));
            var unexpected = errors.Where(l => !expectedMarkers.Any(m => l.Contains(m, StringComparison.Ordinal))).ToList();
            Cli.Check(unexpected.Count == 0, $"Player.log of run {run} has no error or exception lines beyond {string.Join(", ", expectedMarkers)}",
                "no unexpected error lines", string.Join(" || ", unexpected.Select(l => Cli.Truncate(l, 160)).Take(6)));
            foreach (string m in expectedMarkers)
            {
                int count = errors.Count(l => l.Contains(m, StringComparison.Ordinal));
                Cli.Check(count > 0, $"Player.log of run {run} contains the expected marker {m}", "at least one line", count);
            }
            string[] rwhIssues = rwh.Split('\n').Where(l => l.Contains("IPC_ERROR") || l.Contains("GAME_START_FAILED") || l.Contains("STOP_FAILED") || l.Contains("HOOK_FAILED")).ToArray();
            Cli.Check(rwhIssues.Length == 0, $"rwh.log of run {run} has no IPC_ERROR/GAME_START_FAILED/STOP_FAILED/HOOK_FAILED", "none", string.Join(" || ", rwhIssues.Take(4)));
            string first = player.Split('\n').FirstOrDefault()?.Trim() ?? "";
            Cli.Note($"Player.log {player.Length} bytes, first line: {Cli.Truncate(first, 160)}; {lines.Count} error-level lines, {errors.Count} outside the benign list");
            return errors;
        }
    }

    // ---------------------------------------------------------------- game/automation
    public static async Task GameAutomation()
    {
        Game.Mount();
        var run = await Game.Run("default", "-quicktest");
        long n = Game.Number(run);
        Cli.Require(n > 0, "run returns a positive run number", "> 0", run);
        Cli.Equal("running", (string?)run["state"], "run reports running");
        Cli.Require(run["ready"]?.GetValue<bool>() == true, "run returns only after technical readiness", true, run["ready"]);
        string log = (string?)run["log"] ?? "";
        Cli.Check(log == Game.RunLog(n) && File.Exists(Stand.At(log)), "run.log addresses this Run's Player.log", Game.RunLog(n), log);
        var status = await Stand.Status();
        Cli.Check((string?)status["state"] == "running" && (bool?)status["busy"] == true && (bool?)status["ready"] == true && (bool?)status["responsive"] == true && (string?)status["execState"] == "idle" && status["exitCode"]?.GetValue<object>() == null,
            "status during the Run: running, busy, ready, responsive, execState idle, exitCode null", "running/busy/ready/responsive/idle/null", status);
        Cli.Check(DateTimeOffset.TryParse((string?)status["startedAt"], out var started) && Math.Abs((DateTimeOffset.UtcNow - started).TotalMinutes) < 10, "startedAt is an RFC 3339 UTC timestamp of this launch", status["startedAt"]);
        // Readiness does not wait for the game scenario: -quicktest is still loading here.
        var state = await Game.Exec("Console.WriteLine(Current.ProgramState);");
        Cli.Check(Game.Out2(state) is "Entry\n" or "Playing\n", "exec works right after readiness (technical, independent of the loading scenario)", "Entry or Playing", Game.Out2(state));
        var streams = await Game.Exec("Console.WriteLine(\"out-μάρκερ\"); Console.Error.Write(\"err-noeol\"); Console.Write(\"noeol\");");
        Cli.Check(Game.Out2(streams) == "out-μάρκερ\nnoeol" && (string?)streams["stderr"] == "err-noeol", "exec JSON keeps stdout and stderr separately and exactly", "stdout out-μάρκερ\\nnoeol / stderr err-noeol", streams);
        var busy = await Cli.Fail("STAND_BUSY", ["run", "--", .. Game.ModeArgs]);
        Cli.Equal(n, Game.Number2(busy["activeRun"]), "a competing run is refused with activeRun");
        await Cli.Fail("STAND_BUSY", "update-mods");
        await Cli.Fail("STAND_BUSY", "init");
        var check = await Cli.Call("update-mods", "--check");
        Cli.Note($"update-mods --check during the Run: {check.ToJsonString()}");
        var plain = await Cli.Plain("status");
        // Plain output is the human form (m-output via RWH.PlainOutput): state capitalized, idle worded, never JSON.
        Cli.Check(plain.Code == 0 && plain.Stdout.Contains("Running", StringComparison.Ordinal) && plain.Stdout.Contains($"Run #{n}", StringComparison.Ordinal), "plain status prints the live Run without JSON", "exit 0, Run #N · Running", plain);
        var stop = await Cli.Call("stop");
        Cli.Check(Game.Number(stop) == n && (string?)stop["state"] == "finished" && (string?)stop["reason"] == "stopped" && (bool?)stop["forced"] == false && stop["exitCode"]?.ToString() == "0" && (string?)stop["log"] == log,
            "stop: same run, finished, stopped, not forced, exitCode 0, log path", $"{n} finished stopped false 0 {log}", stop);
        status = await Stand.Status();
        Cli.Check((string?)status["state"] == "finished" && (bool?)status["busy"] == false && status["responsive"]?.GetValue<object>() == null && status["execState"]?.GetValue<object>() == null && (string?)status["log"] == log,
            "status after stop: finished, not busy, responsive null, execState null, same log", status);
        var after = await Cli.Fail("RUNTIME_UNAVAILABLE", "exec", "Console.WriteLine(1);");
        Cli.Check((string?)after["stdout"] is null or "" && (string?)after["stderr"] is null or "", "exec after the Run ended is refused with RUNTIME_UNAVAILABLE and carries no script output", after);
        var again = await Cli.Call("stop");
        Cli.Check(Game.Number(again) == n && (string?)again["reason"] == "alreadyIdle" && (string?)again["state"] == "finished", "repeated stop is alreadyIdle on the same Run", again);
        var plainStop = await Cli.Plain("stop");
        Cli.Check(plainStop.Code == 0 && plainStop.Stdout.Contains("No active session", StringComparison.Ordinal) && !plainStop.Stdout.Contains("alreadyIdle", StringComparison.Ordinal), "plain stop on an idle stand", "○ No active session", plainStop.Stdout);
        // The stand is released: the next run is accepted without any prompt (stdin is closed by the runner).
        var run2 = await Game.Run();
        long n2 = Game.Number(run2);
        Cli.Check(n2 == n + 1 && (string?)run2["state"] == "running", "the stand accepts the next run immediately (released, new number)", $"{n + 1} running", run2);
        var stop2 = await Cli.Call("stop");
        Cli.Check(Game.Number(stop2) == n2 && (string?)stop2["state"] == "finished" && stop2["exitCode"]?.ToString() == "0", "second stop finishes the second Run with exitCode 0", stop2);
        var snapshot = Stand.Run()!;
        int? pid = snapshot["game"]?["pid"]?.GetValue<int>();
        Cli.Check(pid is { } p && !Cli.Alive(p), "no game process of the stand survives finalization", "pid gone", pid);
        Cli.Check(Stand.RunNumbers().SequenceEqual([n, n2]) && Stand.LatestTarget() == n2.ToString("D4"), "history holds both Runs and latest points to the newest", $"{n},{n2}", Stand.LatestTarget());
        string rwhLog = Stand.Text($".rwh/runs/{n:D4}/logs/rwh.log");
        Cli.Check(rwhLog.Contains("Accepted") && rwhLog.Contains("Ready") && rwhLog.Contains("Finalized stopped exitCode=0"), "rwh.log records Accepted, Ready and Finalized stopped exitCode=0", rwhLog[^400..]);
        Game.Audit(n); Game.Audit(n2);
    }

    
    // ---------------------------------------------------------------- game/runtime
    public static async Task GameRuntime()
    {
        Game.Mount();
        // The default imports are documented once, in the cs-scripting reference (m-compilation.imports).
        var help = await Cli.Plain("--help", "cs-scripting");
        foreach (string ns in new[] { "System", "System.Collections.Generic", "System.Linq", "System.Threading", "System.Threading.Tasks", "Verse", "RimWorld", "UnityEngine", "RWHRuntime" })
            Cli.Check(help.Stdout.Contains($"using {ns};", StringComparison.Ordinal), $"rwh --help cs-scripting lists the default import {ns}");
        var run = await Game.Run("default", "-quicktest");
        long n = Game.Number(run);
        // Imports: everything below compiles without a single using directive.
        var imports = await Game.Exec("var l = new List<int>{1,2}; Console.WriteLine($\"{l.Select(x=>x*2).Sum()} {Find.TickManager != null} {Time.frameCount >= 0} {RWH.CancellationToken.CanBeCanceled} {typeof(RimWorld.IncidentDef).Name} X\");");
        Cli.Equal("6 True True True IncidentDef X\n", Game.Out2(imports), "default imports cover System, Linq, Threading, Tasks, Verse, RimWorld, UnityEngine and RWHRuntime");
        var extra = await Game.Exec("using System.Reflection; Console.WriteLine(typeof(string).GetMethod(\"ToString\", Type.EmptyTypes) != null);");
        Cli.Equal("True\n", Game.Out2(extra), "an explicit additional using works");
        var ambiguous = await Cli.Fail("COMPILE_ERROR", "exec", "Console.WriteLine(typeof(Random));");
        Cli.Check(((string?)ambiguous["message"])!.Contains("CS0104", StringComparison.Ordinal), "an ambiguous name (System/UnityEngine Random) is a Roslyn diagnostic, never auto-resolved", ambiguous["message"]);
        var qualified = await Game.Exec("Console.WriteLine(typeof(UnityEngine.Random).FullName);");
        Cli.Equal("UnityEngine.Random\n", Game.Out2(qualified), "the qualified name resolves");
        var priv = await Cli.Fail("COMPILE_ERROR", "exec", "Console.WriteLine(TestMod.Probe.Secret());");
        Cli.Check(((string?)priv["message"])!.Contains("CS0122", StringComparison.Ordinal) || ((string?)priv["message"])!.Contains("CS0117", StringComparison.Ordinal), "private members of a loaded mod are not accessible", priv["message"]);
        var syntax = await Cli.Fail("COMPILE_ERROR", "exec", "Console.WriteLine(");
        Cli.Check(Regex.IsMatch((string?)syntax["message"] ?? "", @"stdin\.csx\(1,\d+\): error CS\d+"), "compilation diagnostics carry file, line, column and compiler code", "stdin.csx(1,N): error CSxxxx", syntax["message"]);
        await Game.Exec("class PreviousScriptType { public static int X = 1; }");
        var isolated = await Cli.Fail("COMPILE_ERROR", "exec", "Console.WriteLine(PreviousScriptType.X);");
        Cli.Check(((string?)isolated["message"])!.Contains("CS0103", StringComparison.Ordinal), "types of a previous script are not visible to the next", isolated["message"]);
        var mod = await Game.Exec("Console.WriteLine(TestMod.Probe.Calculate(41) + \" \" + TestMod.Probe.Calculate(\"abc\"));");
        Cli.Equal("42 3\n", Game.Out2(mod), "the script reaches the loaded test mod");
        var roslyn = await Game.Exec("Console.WriteLine(string.Join(\", \", AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name is \"Microsoft.CodeAnalysis.CSharp\" or \"RWHRuntime.Scripting\" or \"RWHRuntime\").Select(a => a.GetName().Name + \"@\" + (a.Location == \"\" ? \"memory\" : \"file\"))));");
        Cli.Check(Game.Out2(roslyn).Contains("Microsoft.CodeAnalysis.CSharp@", StringComparison.Ordinal) && Game.Out2(roslyn).Contains("RWHRuntime.Scripting@", StringComparison.Ordinal), "Roslyn and RWHRuntime.Scripting are loaded inside the game process", Game.Out2(roslyn));
        var runtimeVersion = await Game.Exec("Console.WriteLine(typeof(RWH).Assembly.GetName().Version + \" \" + typeof(RWH).Assembly.GetName().Name);");
        // The interface version is what the loaded Runtime must match (m-runtime-client.availability), not the product SemVer.
        string interfaceVersion = (string?)((await Cli.Call("--version", "--json"))["interface"]) ?? "";
        string[] rt = Game.Out2(runtimeVersion).Split(' ');
        Cli.Check(interfaceVersion.Length > 0 && rt[0].Split('.').Take(3).SequenceEqual(interfaceVersion.Split('.')), "loaded Runtime version equals the CLI interface version", interfaceVersion, rt[0]);
        // Thread identity: the script and its continuations run on the thread that draws the window.
        await Game.Exec("TestMod.Probe.Open(); await RWH.WaitFrames(3);");
        var thread = await Game.Exec("var a = Thread.CurrentThread.ManagedThreadId; await RWH.WaitFrames(3); var b = Thread.CurrentThread.ManagedThreadId; await Task.Delay(50); var c = Thread.CurrentThread.ManagedThreadId; await RWH.WaitTicks(2); var d = Thread.CurrentThread.ManagedThreadId; Console.WriteLine($\"{a} {b} {c} {d} {TestMod.Probe.MainThreadId}\");");
        var ids = Game.Out2(thread).Trim().Split(' ').Select(long.Parse).ToArray();
        Cli.Check(ids.Length == 5 && ids[0] == ids[1] && ids[0] == ids[2] && ids[0] == ids[3], "thread id is identical before and after WaitFrames, Task.Delay and WaitTicks", "first four equal", Game.Out2(thread));
        if (Game.Rendering) Cli.Check(ids[4] != 0 && ids[0] == ids[4], "the script thread is the thread that draws the window", ids[0], ids[4]);
        else Cli.Check(ids[4] == 0, "headless draws no window (ProbeWindow.DoWindowContents never ran)", 0, ids[4]);
        // Waits: default, several, zero, negative.
        var waits = await Game.Exec("""
            var f0 = Time.frameCount; await RWH.WaitFrames(); var f1 = Time.frameCount;
            await RWH.WaitFrames(5); var f2 = Time.frameCount; await RWH.WaitFrames(0); var f3 = Time.frameCount;
            string neg; try { await RWH.WaitFrames(-1); neg = "none"; } catch (ArgumentOutOfRangeException) { neg = "frames"; }
            try { await RWH.WaitTicks(-1); neg += "+none"; } catch (ArgumentOutOfRangeException) { neg += "+ticks"; }
            await RWH.WaitTicks(0);
            Console.WriteLine($"{f1 - f0} {f2 - f1} {f3 - f2} {neg} {RWH.CancellationToken.IsCancellationRequested}");
            """);
        var w = Game.Out2(waits).Trim().Split(' ');
        Cli.Check(w.Length == 5 && int.Parse(w[0]) >= 1 && int.Parse(w[1]) >= 5 && int.Parse(w[2]) >= 0 && w[3] == "frames+ticks" && w[4] == "False", "WaitFrames default=1 and N≥N complete, zero is immediate, negative throws ArgumentOutOfRangeException, token fresh", "≥1 ≥5 ≥0 frames+ticks False", w);
        await Game.WaitPlaying();
        var ticks = await Game.Exec("var t0 = Find.TickManager.TicksGame; await RWH.WaitTicks(20); Console.WriteLine($\"{Find.TickManager.TicksGame - t0} {Find.TickManager.Paused}\");");
        Cli.Equal("20 False\n", Game.Out2(ticks), "WaitTicks(20) returns after exactly 20 simulation ticks");
        // Pause: frames continue, ticks never advance, WaitTicks is cancelled by exec timeout without unpausing.
        await Game.Exec("Find.TickManager.CurTimeSpeed = TimeSpeed.Paused; await RWH.WaitFrames(3); Console.WriteLine(Find.TickManager.Paused);");
        var pausedWait = await Game.Exec("var f0 = Time.frameCount; var k0 = Find.TickManager.TicksGame; await RWH.WaitFrames(10); Console.WriteLine($\"{Time.frameCount - f0} {Find.TickManager.TicksGame - k0} {Find.TickManager.Paused}\");");
        var pw = Game.Out2(pausedWait).Trim().Split(' ');
        Cli.Check(pw.Length == 3 && int.Parse(pw[0]) >= 10 && pw[1] == "0" && pw[2] == "True", "on pause WaitFrames keeps counting updates and no tick passes", "≥10 0 True", pw);
        var sw = Stopwatch.StartNew();
        var cancelledWait = await Game.ExecFail("EXEC_TIMEOUT", "await RWH.WaitTicks(3); Console.WriteLine(\"never\");", 3);
        Cli.Check(sw.ElapsedMilliseconds is >= 2500 and < 9000 && Game.Out2(cancelledWait) == "", "WaitTicks on pause honours the exec timeout (EXEC_TIMEOUT, no partial stdout) within the limit", "EXEC_TIMEOUT after ~3 s", cancelledWait);
        if (await Game.WaitExecIdle()) Cli.Check(true, "execState returns to idle after the cancelled wait"); else Cli.Check(false, "execState returns to idle after the cancelled wait");
        var stillPaused = await Game.Exec("Console.WriteLine(Find.TickManager.Paused); Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;");
        Cli.Equal("True\n", Game.Out2(stillPaused), "cancelling WaitTicks does not lift the pause");
        var multi = await Game.Exec("var f0 = Time.frameCount; var k0 = Find.TickManager.TicksGame; await RWH.WaitFrames(120); Console.WriteLine($\"{(Find.TickManager.TicksGame - k0) / (double)(Time.frameCount - f0):F3} {Time.frameCount - f0}\");");
        var m = Game.Out2(multi).Trim().Split(' ');
        Cli.Note($"ticks per frame at Ultrafast in {Game.Mode} mode: {m[0]} (over {m[1]} frames)");
        if (Game.Rendering) Cli.Check(double.Parse(m[0], System.Globalization.CultureInfo.InvariantCulture) >= 1, "at Ultrafast several ticks pass per rendered frame", "≥1", m[0]);
        else Cli.Note("several ticks per frame: not asserted in headless (frames run far faster than the tick clock)");
        // Errors and cancellation.
        var boom = await Cli.Fail("SCRIPT_ERROR", "exec", "throw new InvalidOperationException(\"boom-runtime\");");
        Cli.Check(((string?)boom["message"])!.Contains("boom-runtime", StringComparison.Ordinal), "an unhandled script exception is SCRIPT_ERROR with its message", boom["message"]);
        var fresh = await Game.Exec("Console.WriteLine(RWH.CancellationToken.IsCancellationRequested);");
        Cli.Equal("False\n", Game.Out2(fresh), "the next exec gets an independent, uncancelled token");
        var loop = await Game.ExecFail("EXEC_TIMEOUT", "while (true) { RWH.CancellationToken.ThrowIfCancellationRequested(); await Task.Delay(50, RWH.CancellationToken); }", 2);
        var idle = await Stand.WaitExecState(["idle", "cancelling"]);
        if (idle == "cancelling") { var competing = await Cli.Fail("EXEC_BUSY", "exec", "Console.WriteLine(1);"); Cli.Note($"EXEC_BUSY observed while the cancelled script was still finishing: {competing.ToJsonString()}"); }
        if (await Game.WaitExecIdle()) Cli.Check(true, "cooperatively cancelled loop finishes and execState is idle"); else Cli.Check(false, "cooperatively cancelled loop finishes and execState is idle");
        var alive = await Game.Exec("Console.WriteLine(Current.ProgramState);");
        Cli.Equal("Playing\n", Game.Out2(alive), "the game keeps running after the cancelled script");
        // Output routing: script streams vs the game log.
        var routed = await Game.Exec("Console.WriteLine(\"out-«_marker»\"); Console.Error.WriteLine(\"err-marker\"); Log.Message(\"RWH_GAME_LOG_MARKER\");");
        Cli.Check(Game.Out2(routed) == "out-«_marker»\n" && Game.Norm((string?)routed["stderr"] ?? "") == "err-marker\n" && !Game.Out2(routed).Contains("RWH_GAME_LOG_MARKER"), "stdout/stderr carry only the script's streams", routed);
        string? logText = null;
        for (int i = 0; i < 50 && (logText = File.Exists(Stand.At(Game.RunLog(n))) ? Stand.Text(Game.RunLog(n)) : null)?.Contains("RWH_GAME_LOG_MARKER", StringComparison.Ordinal) != true; i++) await Task.Delay(100);
        Cli.Check(logText?.Contains("RWH_GAME_LOG_MARKER", StringComparison.Ordinal) == true, "the game's own Log.Message goes to Player.log (within 5 s), not to exec stdout", "RWH_GAME_LOG_MARKER in Player.log", "found" );
        // Detached tasks (07.26): exec frees the slot before the task completes.
        var detached = await Game.Exec("TestMod.Probe.Gate = new TaskCompletionSource<bool>(); _ = Task.Run(async () => { await TestMod.Probe.Gate.Task; TestMod.Probe.SignalSeen = true; }); Console.WriteLine(\"started\");");
        Cli.Equal("started\n", Game.Out2(detached), "a script may leave a detached task");
        var before = await Game.Exec("Console.WriteLine(TestMod.Probe.SignalSeen);");
        Cli.Equal("False\n", Game.Out2(before), "exec is free while the detached task still waits (no signal yet)");
        var release = await Game.Exec("TestMod.Probe.Gate!.SetResult(true); await Task.Delay(300); Console.WriteLine(TestMod.Probe.SignalSeen);");
        Cli.Equal("True\n", Game.Out2(release), "the detached task completes once the test releases it");
        var held = await Cli.Background("exec", "--timeout", "30", "await Task.Delay(3000); Console.WriteLine(\"held-done\");");
        await Task.Delay(800);
        var running = await Stand.Status();
        var busyExec = await Cli.Fail("EXEC_BUSY", "exec", "Console.WriteLine(1);");
        Cli.Check((string?)running["execState"] == "running" && (bool?)running["busy"] == true, "awaited work keeps execState running while the stand is busy", "running", running);
        var done = await held.Result();
        Cli.Check(done.Code == 0 && done.Stdout.Contains("held-done"), "the awaited script finishes normally", done.Stdout);
        Cli.Check(await Game.WaitExecIdle(), "execState returns to idle after the awaited script");
        var stop = await Cli.Call("stop");
        Cli.Check((string?)stop["state"] == "finished" && stop["exitCode"]?.ToString() == "0", "stop finishes the Run with exitCode 0", stop);
        Game.Audit(n);
    }

    // ---------------------------------------------------------------- game/input
    const string ProbeQuery = """
        var w = (TestMod.ProbeWindow)Find.WindowStack.Windows.First(x => x is TestMod.ProbeWindow);
        Console.WriteLine($"{w.Changed}|{w.TextValue}|{w.ButtonCenter.X},{w.ButtonCenter.Y}|{w.TextCenter.X},{w.TextCenter.Y}|{Prefs.UIScale}|{Input.mousePosition.x:F0},{Input.mousePosition.y:F0}|{Input.GetKey(KeyCode.LeftShift)}|{Input.GetMouseButton(0)}|{TestMod.ProbeWindow.ButtonLocal.x:F0},{TestMod.ProbeWindow.ButtonLocal.y:F0}|{TestMod.ProbeWindow.TextLocal.x:F0},{TestMod.ProbeWindow.TextLocal.y:F0}");
        Console.WriteLine(string.Join(" || ", w.Events));
        w.Events.Clear();
        """;

    static async Task<Probe> ProbeState()
    {
        var r = await Game.Exec(ProbeQuery);
        var lines = Game.Out2(r).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) throw new CheckException("probe query returned nothing: " + r);
        var f = lines[0].Split('|');
        if (f.Length < 10) throw new CheckException($"probe query returned {f.Length} fields, expected 10: {r}");
        return new Probe(f[0] == "True", f[1], f[2], f[3], double.Parse(f[4], System.Globalization.CultureInfo.InvariantCulture), f[5], f[6] == "True", f[7] == "True", lines.Length > 1 ? lines[1] : "", f[8], f[9]);
    }

    sealed record Probe(bool Changed, string Text, string Button, string TextCenter, double UiScale, string Mouse, bool ShiftHeld, bool LeftHeld, string Events, string ButtonLocal, string TextLocal)
    {
        public (int X, int Y) ButtonPx => Point(Button);
        public (int X, int Y) TextPx => Point(TextCenter);
        public (int X, int Y) ButtonPt => Point(ButtonLocal);   // window-local UI points of the control centres
        public (int X, int Y) TextPt => Point(TextLocal);
        static (int X, int Y) Point(string s) { var p = s.Split(','); return ((int)double.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture), (int)double.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture)); }
        public string[] List => Events.Split(" || ").Where(e => e.Length > 0).ToArray();
        // Waylith spells event types inconsistently ("mouseDown", "MouseUp", "scrollWheel"): compare case-insensitively.
        public bool HasEvent(string type, string rest) => List.Any(e => e.StartsWith(type + " ", StringComparison.OrdinalIgnoreCase) && e.Contains(rest, StringComparison.Ordinal));
        public IEnumerable<string> OfType(string type) => List.Where(e => e.StartsWith(type + " ", StringComparison.OrdinalIgnoreCase));
        public static (float X, float Y) Position(string e) { var m = Regex.Match(e, @"\((-?[\d.]+), (-?[\d.]+)\)"); return (float.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), float.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)); }
        public string KeyEvents => string.Join(" ", List.Where(e => e.StartsWith("keyDown ", StringComparison.OrdinalIgnoreCase) || e.StartsWith("keyUp ", StringComparison.OrdinalIgnoreCase)).Select(e => e.Split(' ').Take(2).Select(x => x.ToLowerInvariant()).Aggregate((a, b) => a + " " + b)));
    }

    static bool Near((float X, float Y) a, (int X, int Y) b, float tolerance = 2.5f) => Math.Abs(a.X - b.X) <= tolerance && Math.Abs(a.Y - b.Y) <= tolerance;
    static double VectorDistance((float X, float Y) a, (int X, int Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
    static string DeltaY(Probe p)
    {
        var e = p.OfType("scrollWheel").FirstOrDefault();
        // Event text: "scrollWheel None 0 0 (x, y) (deltaX, deltaY)" — the delta is the last parenthesised pair.
        var all = e == null ? Regex.Matches("", @"\((-?[\d.]+), (-?[\d.]+)\)") : Regex.Matches(e, @"\((-?[\d.]+), (-?[\d.]+)\)");
        return all.Count > 0 ? all[^1].Groups[2].Value : "";
    }


    public static async Task GameInput()
    {
        Game.Mount();
        var run = await Game.Run("default");
        long n = Game.Number(run);
        if (!Game.Rendering)
        {
            foreach (var (code, what) in new[] { ("await RWH.Mouse.Move(10, 10);", "Mouse.Move"), ("await RWH.Keyboard.Press(KeyCode.A);", "Keyboard.Press"), ("await RWH.Keyboard.Type(\"κείμενο\");", "Keyboard.Type"), ("Console.WriteLine(RWH.Screen.Resolution.Width);", "Screen.Resolution") })
            {
                var r = await Game.ExecFail("CAPABILITY_UNAVAILABLE", code);
                Cli.Check(true, $"headless: {what} is CAPABILITY_UNAVAILABLE without a window");
            }
            var stopH = await Cli.Call("stop");
            Cli.Check((string?)stopH["state"] == "finished", "stop after the refusals", stopH);
            Game.Audit(n);
            Cli.Skip($"window input checks need a game window: rerun with --game-mode visible (or nowindow); current mode is {Game.Mode}");
            return;
        }
        await Game.Exec("TestMod.Probe.Open(); await RWH.WaitFrames(2); Console.WriteLine(\"opened\");");
        var s0 = await ProbeState();
        var (bx, by) = s0.ButtonPx;
        var (tx, ty) = s0.TextPx;
        Cli.Note($"probe geometry: button centre {bx},{by} px, text centre {tx},{ty} px (window-local points {s0.ButtonPt.X},{s0.ButtonPt.Y} / {s0.TextPt.X},{s0.TextPt.Y}), UI scale {s0.UiScale}, Input.mousePosition {s0.Mouse}");
        // Pointer: Move puts the hover position on the button without clicking. A pure warp raises no
        // Verse mouse event, so the evidence is the game's own pointer position and the untouched state.
        var moved = await Game.Exec($"await RWH.Mouse.Move({bx},{by}); await RWH.WaitFrames(2); Console.WriteLine($\"{{Input.mousePosition.x:F0}},{{Input.mousePosition.y:F0}}\");");
        string movedTo = Game.Out2(moved).Trim();
        var (mx, my) = s0.ButtonPt with { }; var mp = movedTo.Split(','); mx = int.Parse(mp[0]); my = int.Parse(mp[1]);
        Cli.Check(!s0.Changed, "Move alone does not click the control", "Changed false", s0.Changed);
        Cli.Check(mx == bx, "after Move the game's pointer x equals the requested frame coordinate", bx, movedTo);
        Cli.Note($"Input.mousePosition after Move({bx},{by}): {movedTo} → y offset {my - by} px (window decoration / frame vs window coordinate space; clicks below land on the control, so the frame→window conversion in RWHR accounts for it)");
        var persisted = await Game.Exec("Console.WriteLine($\"{Input.mousePosition.x:F0},{Input.mousePosition.y:F0}\");");
        Cli.Equal(movedTo + "\n", Game.Out2(persisted), "the pointer position persists across exec calls without moving");
        // Click, button choice, double click.
        var s1 = await ProbeState();
        Cli.Check(!s1.Changed, "the control is still untouched after Move", false, s1.Events);
        await Game.Exec($"await RWH.Mouse.Click({bx},{by}); await RWH.WaitFrames(2);");
        var s2 = await ProbeState();
        var down = s2.OfType("mouseDown").FirstOrDefault() ?? "";
        Cli.Check(s2.Changed && s2.HasEvent("mouseDown", "0 1 ") && s2.HasEvent("mouseUp", "0 0 ") && Near(Probe.Position(down), s2.ButtonPt), "Click at the button centre presses and releases the left button on exactly this control", $"mouseDown button 0 clickCount 1 at {s2.ButtonPt.X},{s2.ButtonPt.Y}, Changed true", s2.Events);
        await Game.Exec($"await RWH.Mouse.Click({bx},{by}, MouseButton.Right); await RWH.WaitFrames(2);");
        var s3 = await ProbeState();
        var rdown = s3.OfType("mouseDown").FirstOrDefault() ?? "";
        Cli.Check(!s3.Changed && s3.HasEvent("mouseDown", "1 1 ") && s3.HasEvent("mouseUp", "1 0 ") && Near(Probe.Position(rdown), s3.ButtonPt), "the button argument selects the right button and the left-only control does not react", "mouseDown button 1 at the control, Changed false", s3.Events);
        await Game.Exec($"await RWH.Mouse.DoubleClick({bx},{by}); await RWH.WaitFrames(3);");
        var s4 = await ProbeState();
        var clicks = s4.OfType("mouseDown").ToArray();
        // Two toggles return the control to its original state, so Changed itself is not part of this check.
        Cli.Check(clicks.Length == 2 && clicks[0].Contains(" 0 1 ", StringComparison.Ordinal) && clicks[1].Contains(" 0 2 ", StringComparison.Ordinal), "the game recognizes DoubleClick as a double click (clickCount 1 then 2)", "two mouseDown with clickCount 1, 2", s4.Events);
        // Drag: press at the start, held moves through intermediate frames (Verse reports them as MouseDrag), release at the end.
        await Game.Exec($"await RWH.Mouse.Drag({bx},{by},{tx},{ty}); await RWH.WaitFrames(2);");
        var s5 = await ProbeState();
        var mouse = s5.List.Where(e => Regex.IsMatch(e, @"^mouse", RegexOptions.IgnoreCase)).ToArray();
        var drags = s5.OfType("mouseDrag").ToArray();
        bool dragOk = mouse.Length >= 4 && drags.Length >= 2 && Near(Probe.Position(mouse[0]), s5.ButtonPt) && Near(Probe.Position(mouse[^1]), s5.TextPt)
            && drags.Select(Probe.Position).Select(p => VectorDistance(p, s5.ButtonPt)).SequenceEqual(drags.Select(Probe.Position).Select(p => VectorDistance(p, s5.ButtonPt)).OrderBy(d => d));
        Cli.Check(dragOk, "Drag presses at the start, moves through intermediate frames with the button held (MouseDrag events moving monotonically) and releases at the end point", $"mouseDown at {s5.ButtonPt.X},{s5.ButtonPt.Y} → ≥2 MouseDrag → mouseUp at {s5.TextPt.X},{s5.TextPt.Y}", s5.Events);
        // Scroll direction (07.11 contract: positive steps scroll up, negative down; Verse/Unity: scroll up = positive delta.y).
        await Game.Exec($"await RWH.Mouse.Move({tx},{ty}); await RWH.Mouse.Scroll(2); await RWH.WaitFrames(2);");
        var s6 = await ProbeState();
        await Game.Exec("await RWH.Mouse.Scroll(-2); await RWH.WaitFrames(2);");
        var s7 = await ProbeState();
        string up = DeltaY(s6), down2 = DeltaY(s7);
        Cli.Check(up.Length > 0 && down2.Length > 0 && double.Parse(up, System.Globalization.CultureInfo.InvariantCulture) > 0 && double.Parse(down2, System.Globalization.CultureInfo.InvariantCulture) < 0,
            "positive Scroll steps scroll up (positive delta.y to the game) and negative steps scroll down", "up>0, down<0", $"Scroll(2) → delta.y {up}; Scroll(-2) → delta.y {down2}");
        // Keyboard.
        await Game.Exec("await RWH.Keyboard.Press(KeyCode.A); await RWH.WaitFrames(2);");
        var k1 = await ProbeState();
        Cli.Equal("keydown a keyup a", k1.KeyEvents, "a single Press sends KeyDown then KeyUp (actual: " + Cli.Truncate(k1.Events, 300) + ")");
        await Game.Exec("await RWH.Keyboard.Press(KeyCode.LeftControl, KeyCode.A); await RWH.WaitFrames(2);");
        var k2 = await ProbeState();
        Cli.Equal("keydown leftcontrol keydown a keyup a keyup leftcontrol", k2.KeyEvents, "Press(Ctrl, A) presses in argument order and releases in reverse (actual: " + Cli.Truncate(k2.Events, 300) + ")");
        var heldShift = await Game.Exec("await RWH.Keyboard.Down(KeyCode.LeftShift); await RWH.WaitFrames(3); Console.WriteLine(Input.GetKey(KeyCode.LeftShift)); await RWH.Keyboard.Up(KeyCode.LeftShift); await RWH.WaitFrames(2);");
        var k3 = await ProbeState();
        Cli.Check(Game.Out2(heldShift).Trim() == "True" && k3.KeyEvents == "keydown leftshift keyup leftshift" && !k3.ShiftHeld, "Down holds Shift across several frames until Up (actual: " + Cli.Truncate(k3.Events, 300) + ")", "held True; keydown leftshift … keyup leftshift", Game.Out2(heldShift).Trim() + " / " + k3.KeyEvents);
        await Game.Exec($"await RWH.Mouse.Click({tx},{ty}); await RWH.Keyboard.Press(KeyCode.LeftControl, KeyCode.A); await RWH.Keyboard.Type(\"Νέα αποικία\"); await RWH.WaitFrames(2);");
        var k4 = await ProbeState();
        Cli.Equal("Νέα αποικία", k4.Text, "Type enters «Νέα αποικία» into the focused field (layout independent)");
        // Release on every exit path.
        await Game.Exec("await RWH.Keyboard.Down(KeyCode.B); await RWH.Mouse.Down(); Console.WriteLine($\"{Input.GetKey(KeyCode.B)} {Input.GetMouseButton(0)}\");");
        var r1 = await Game.Exec("Console.WriteLine($\"{Input.GetKey(KeyCode.B)} {Input.GetMouseButton(0)}\");");
        Cli.Equal("False False\n", Game.Out2(r1), "normal completion releases held virtual keys and buttons");
        await Cli.Fail("SCRIPT_ERROR", "exec", "await RWH.Keyboard.Down(KeyCode.C); await RWH.Mouse.Down(MouseButton.Right); throw new Exception(\"after-down\");");
        var r2 = await Game.Exec("Console.WriteLine($\"{Input.GetKey(KeyCode.C)} {Input.GetMouseButton(2)}\");");
        Cli.Equal("False False\n", Game.Out2(r2), "an exception releases held virtual keys and buttons");
        await Game.ExecFail("EXEC_TIMEOUT", "await RWH.Keyboard.Down(KeyCode.D); await RWH.Mouse.Down(); await Task.Delay(10000);", 2);
        await Game.WaitExecIdle();
        var r3 = await Game.Exec("Console.WriteLine($\"{Input.GetKey(KeyCode.D)} {Input.GetMouseButton(0)} {RWH.CancellationToken.IsCancellationRequested}\");");
        Cli.Equal("False False False\n", Game.Out2(r3), "a cancelled script releases held virtual keys and buttons");
        await Game.ExecFail("EXEC_TIMEOUT", "await RWH.Keyboard.Press(KeyCode.E, KeyCode.F, KeyCode.G, KeyCode.H, KeyCode.I, KeyCode.J); await Task.Delay(10000);", 2);
        await Game.WaitExecIdle();
        var r4 = await Game.Exec("Console.WriteLine($\"{Input.GetKey(KeyCode.E)}{Input.GetKey(KeyCode.F)}{Input.GetKey(KeyCode.J)}\");");
        Cli.Equal("FalseFalseFalse\n", Game.Out2(r4), "an interrupted Press leaves no virtual key held");

        // Argument validation.
        var args = await Game.Exec("int rejected = 0; try { await RWH.Mouse.Click(-1, 0); } catch (ArgumentException) { rejected++; } try { await RWH.Mouse.Click(RWH.Screen.Resolution.Width, 0); } catch (ArgumentException) { rejected++; } try { await RWH.Mouse.Scroll(0); } catch (ArgumentException) { rejected++; } Console.WriteLine(rejected);");
        Cli.Check(Game.Out2(args).Trim() is "2" or "3", "coordinates outside the frame are ArgumentException", "2 or 3", Game.Out2(args));
        var stop = await Cli.Call("stop");
        Cli.Check((string?)stop["state"] == "finished", "stop finishes the Run", stop);
        Game.Audit(n);
        Cli.Note("MANUAL: physical mouse motion/keys of the human at the window and the system cursor not being displaced need a person at the desktop (07.11–07.12 verification).");
    }

    // ---------------------------------------------------------------- game/visual
    public static async Task GameVisual()
    {
        Game.Mount();
        var run = await Game.Run("default");
        long n = Game.Number(run);
        string shots = $".rwh/runs/{n:D4}/screenshots";
        if (!Game.Rendering)
        {
            foreach (var (code, what) in new[] { ("Console.WriteLine(await RWH.Screen.Screenshot());", "Screenshot"), ("Console.WriteLine(RWH.Screen.Resolution.Width);", "Screen.Resolution"), ("Console.WriteLine(await RWH.Screen.Screenshot(0,0,10,10));", "cropped Screenshot") })
                await Game.ExecFail("CAPABILITY_UNAVAILABLE", code);
            Cli.Check(!Directory.Exists(Stand.At(shots)) || Directory.GetFiles(Stand.At(shots)).Length == 0, "headless: no screenshot file is written", "empty screenshots/", shots);
            var stopH = await Cli.Call("stop");
            Cli.Check((string?)stopH["state"] == "finished", "stop after the refusals", stopH);
            Game.Audit(n);
            Cli.Skip($"screenshot checks need rendering: rerun with --game-mode visible (or nowindow); current mode is {Game.Mode}");
            return;
        }
        await Game.Exec("TestMod.Probe.Open(); await RWH.WaitFrames(3);");
        var res = await Game.Exec("var (w, h) = RWH.Screen.Resolution; Console.WriteLine($\"{w}x{h}\");");
        var full = await Game.Exec("Console.WriteLine(await RWH.Screen.Screenshot());");
        string p1 = Game.Out2(full).Trim();
        Cli.Check(full["stdout"]!.GetValue<string>().EndsWith("\n") && (string?)full["stderr"] == "", "Screenshot returns the path only when the script prints it", full);
        string expected1 = $"{shots}/0001.png";
        Cli.Check(p1 == expected1 && File.Exists(Stand.At(expected1)), "first automatic name is .rwh/runs/<run>/screenshots/0001.png and is readable right after the await", expected1, p1);
        var p1File = Png.Load(Stand.At(expected1));
        Cli.Check($"{p1File.Width}x{p1File.Height}" == Game.Out2(res).Trim(), "Resolution equals the full PNG size", Game.Out2(res).Trim(), $"{p1File.Width}x{p1File.Height}");
        var silent = await Game.Exec("await RWH.Screen.Screenshot();");
        Cli.Check(Game.Out2(silent) == "" && (string?)silent["stderr"] == "", "Screenshot without Console.WriteLine leaves stdout and stderr empty", silent);
        Cli.Check(File.Exists(Stand.At($"{shots}/0002.png")), "a second automatic name is a distinct file 0002.png");
        var before = await Game.Exec("Console.WriteLine(await RWH.Screen.Screenshot(\"before\"));");
        Cli.Equal($"{shots}/before.png\n", Game.Out2(before), "explicit name without extension becomes before.png");
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Stand.At($"{shots}/before.png"))));
        var collision = await Game.ExecFail("SCRIPT_ERROR", "Console.WriteLine(await RWH.Screen.Screenshot(\"before\"));");
        Cli.Check(((string?)collision["message"])!.Contains("IOException", StringComparison.Ordinal), "an occupied explicit name fails with IOException", collision["message"]);
        var collision2 = await Game.ExecFail("SCRIPT_ERROR", "Console.WriteLine(await RWH.Screen.Screenshot(0, 0, 4, 4, \"before.png\"));");
        Cli.Check(((string?)collision2["message"])!.Contains("IOException", StringComparison.Ordinal), "the crop overload rejects the same name written as before.png", collision2["message"]);
        Cli.Check(hash == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Stand.At($"{shots}/before.png")))), "a refused name keeps the existing file unchanged");
        foreach (string badName in new[] { "dir/name.png", "dir\\\\name.png" })
        {
            var r = await Game.ExecFail("SCRIPT_ERROR", $"Console.WriteLine(await RWH.Screen.Screenshot({Game.Quote(badName)}));");
            Cli.Check(((string?)r["message"])!.Contains("ArgumentException", StringComparison.Ordinal) || ((string?)r["message"])!.Contains("IOException", StringComparison.Ordinal), $"a path separator in the name is rejected ({badName})", r["message"]);
        }
        await File.WriteAllBytesAsync(Stand.At($"{shots}/0005.png"), new byte[] { 1 });
        string[] beforeNames = Directory.GetFiles(Stand.At(shots)).Select(f => Path.GetFileName(f)).ToArray();
        var skip = await Game.Exec("Console.WriteLine(await RWH.Screen.Screenshot());");
        string skippedName = Path.GetFileName(Game.Out2(skip).Trim());
        string[] newNames = Directory.GetFiles(Stand.At(shots)).Select(f => (string?)Path.GetFileName(f)).Except(beforeNames).OfType<string>().ToArray();
        Cli.Check(skippedName.Length > 0 && Regex.IsMatch(skippedName, @"^\d{4}\.png$") && !beforeNames.Contains(skippedName) && newNames.Length == 1 && newNames[0] == skippedName && File.Exists(Stand.At($"{shots}/{skippedName}")),
            "automatic numbering skips occupied names (one new numbered PNG, 0005.png untouched)", "a free NNNN.png different from every existing name", $"{skippedName}; new files: {string.Join(",", newNames)}");
        Cli.Check(File.ReadAllBytes(Stand.At($"{shots}/0005.png")).SequenceEqual(new byte[] { 1 }), "the occupied 0005.png keeps its content");
        var crop = await Game.Exec("Console.WriteLine(await RWH.Screen.Screenshot(100, 50, 640, 480, \"panel.png\"));");
        Cli.Equal($"{shots}/panel.png\n", Game.Out2(crop), "an explicit name with extension is kept");
        // Crop against the full frame on a static scene.
        var both = await Game.Exec("await RWH.Screen.Screenshot(\"full\"); await RWH.Screen.Screenshot(800, 400, 300, 200, \"crop\");");
        var fullPng = Png.Load(Stand.At($"{shots}/full.png")); var cropPng = Png.Load(Stand.At($"{shots}/crop.png"));
        int diff = Png.CountDifferences(cropPng, fullPng, 800, 400);
        Cli.Check(diff == 0, "the crop equals the same region of a full frame (static scene)", "0 differing pixels", diff);
        await Game.Exec("await RWH.Screen.Screenshot(0, 0, 1, 1, \"origin\");");
        var origin = Png.Load(Stand.At($"{shots}/origin.png"));
        Cli.Check(origin.Width == 1 && origin.Height == 1 && origin.At(0, 0) == fullPng.At(0, 0), "the crop origin is the frame's top-left pixel", fullPng.At(0, 0), origin.At(0, 0));
        var bad = await Game.Exec("var res = RWH.Screen.Resolution; int r = 0; try { await RWH.Screen.Screenshot(0, 0, 0, 5); } catch (ArgumentException) { r++; } try { await RWH.Screen.Screenshot(res.Width - 2, res.Height - 2, 5, 5); } catch (ArgumentException) { r++; } Console.WriteLine(r);");
        Cli.Equal("2\n", Game.Out2(bad), "a non-positive or out-of-frame area is ArgumentException");
        // Input changes the game state and the next capture shows it without an extra WaitFrames.
        var probe = await ProbeState();
        var (bx, by) = probe.ButtonPx;
        var red = Png.Load(Stand.At($"{shots}/before.png")).At(bx, by);
        await Game.Exec($"await RWH.Mouse.Click({bx},{by}); Console.WriteLine(await RWH.Screen.Screenshot(\"after\"));");
        var green = Png.Load(Stand.At($"{shots}/after.png")).At(bx, by);
        Cli.Check(red.R > 200 && red.G < 60 && green.G > 200 && green.R < 60, "clicking the control changes its colour red→green and the immediate screenshot already shows it", "red then green at the button centre", $"{red} → {green}");
        var state = await ProbeState();
        Cli.Check(state.Changed, "the control's state confirms the click");
        var stopRun = await Cli.Call("stop");
        // The printed path keeps addressing the specific Run after latest moves on.
        var run2 = await Game.Run(); long n2 = Game.Number(run2);
        Cli.Check(n2 == n + 1 && Stand.LatestTarget() == n2.ToString("D4") && File.Exists(Stand.At(expected1)) && File.Exists(Stand.At($"{shots}/after.png")), "numbered screenshot paths stay valid after latest changes", expected1, Stand.LatestTarget());
        await Cli.Call("stop");
        Game.Audit(n); Game.Audit(n2);
        Cli.Note($"screenshots kept in {Stand.At(shots)}");
    }

    // ---------------------------------------------------------------- game/dpa
    // Installs (or re-arms) a foreign Harmony patch that calls Calculate inside the tick phase.
    const string DpaHead = "using HarmonyLib;\n";
    static string DpaHook(int left, string mode) => $$"""
        sealed class DpaHook { public static int Left = {{left}}; public static string Mode = "{{mode}}"; public static int StrCalls; public static int Ran;
            public static void Postfix() { if (Left-- > 0) { Ran++; if (Mode == "both") { TestMod.Probe.Calculate("str" + StrCalls++); TestMod.Probe.Calculate(Left); } else TestMod.Probe.Calculate(Left); } } }
        var harmony = new Harmony("rwh.e2e.dpa");
        harmony.UnpatchAll("rwh.e2e.dpa");
        var target = AccessTools.Method(typeof(GameComponentUtility), "GameComponentTick");
        harmony.Patch(target, postfix: new HarmonyMethod(typeof(DpaHook), nameof(DpaHook.Postfix)));
        Console.WriteLine("hook " + (target != null));
        """;
    const string DpaState = """
        var asm = LoadedModManager.RunningMods.SelectMany(m => m.assemblies.loadedAssemblies).First(a => a.GetName().Name == "PerformanceAnalyzer");
        var an = asm.GetType("Analyzer.Profiling.Analyzer", true)!; var pc = asm.GetType("Analyzer.Profiling.ProfileController", true)!; var mb = asm.GetType("Analyzer.Modbase", true)!;
        var profiles = (System.Collections.IDictionary)pc.GetProperty("Profiles")!.GetValue(null)!;
        var dpaHarmony = (HarmonyLib.Harmony)mb.GetProperty("Harmony")!.GetValue(null)!;
        Console.WriteLine($"native profiling={an.GetProperty("CurrentlyProfiling")!.GetValue(null)} patched={mb.GetField("isPatched")!.GetValue(null)} profiles={profiles.Count} dpaPatches=[{string.Join(",", dpaHarmony.GetPatchedMethods().Select(m => m.Name))}]");
        """;
    const string DpaUnhook = """var h = new HarmonyLib.Harmony("rwh.e2e.dpa"); h.UnpatchAll("rwh.e2e.dpa"); Console.WriteLine("unhooked");""";
    const string DpaEntry = """var s = RWH.DPA.Snapshot(); var e = s.Entries.FirstOrDefault(x => x.Method.Name == "Calculate"); Console.WriteLine($"{s.Cycles}|{s.Entries.Count}|{e?.Method}|{e?.TotalCalls}|{e?.MaxCalls}|{e?.AverageMs:F6}|{e?.TotalMs:F6}|{e?.Label}|" + string.Join(",", s.Entries.Select(x => x.Method + "=" + x.TotalCalls))); """;

    public static async Task GameDpa()
    {
        Game.Mount();
        if (!Game.DpaAvailable) { Cli.Skip("DPA test mod copy (.work/runtime/DPA) or Harmony (RWH_E2E_HARMONY) not found"); return; }
        // 1. Without the mod: DPA_UNAVAILABLE on first use, everything else keeps working.
        // No -quicktest here: the DPA_UNAVAILABLE checks need no ticks and must not depend on world generation.
        var runA = await Game.Run("default");
        long a = Game.Number(runA);
        await Game.ExecFail("DPA_UNAVAILABLE", "RWH.DPA.Start(typeof(TestMod.Probe));");
        await Game.ExecFail("DPA_UNAVAILABLE", "Console.WriteLine(RWH.DPA.Snapshot().Cycles);");
        await Game.ExecFail("DPA_UNAVAILABLE", "await RWH.DPA.Stop();");
        var still = await Game.Exec("await RWH.WaitFrames(2); Console.WriteLine(TestMod.Probe.Calculate(1));");
        Cli.Equal("2\n", Game.Out2(still), "other Runtime functions work after DPA_UNAVAILABLE");
        await Cli.Call("stop");
        Game.Audit(a);
        // 2. With DPA active.
        var run = await Game.Run("profiling", "-quicktest");
        long n = Game.Number(run);
        var loaded = await Game.Exec("Console.WriteLine(LoadedModManager.RunningMods.Select(m => m.PackageId).ToCommaList());");
        Cli.Check(Game.Out2(loaded).Contains("dubwise.dubsperformanceanalyzer", StringComparison.Ordinal), "DPA is an active mod of this Run", Game.Out2(loaded));
        await Game.WaitPlaying();
        var empty = await Game.Exec("var s = RWH.DPA.Snapshot();");
        Cli.Check(Game.Out2(empty) == "", "Snapshot prints nothing by itself");
        var emptyState = await Game.Exec(DpaEntry);
        var e0 = Game.Out2(emptyState).Trim().Split('|');
        Cli.Check(e0[0] == "0" && e0[1] == "0", "an untouched DPA state has zero cycles and no entries", "0|0|…", e0);
        // MethodInfo: only Calculate(int) is instrumented; direct calls from exec are gated natively.
        var started = await Game.Exec("var m = typeof(TestMod.Probe).GetMethod(\"Calculate\", new[] { typeof(int) })!; RWH.DPA.Start(m, DpaMode.Update); await RWH.WaitFrames(5); " + DpaState);
        Cli.Check(Game.Out2(started).Contains("native profiling=True", StringComparison.Ordinal) && Game.Out2(started).Contains("profiles=1", StringComparison.Ordinal), "Start(MethodInfo) creates exactly one native profiler and starts profiling", Game.Out2(started));
        var direct = await Game.Exec("for (int i = 0; i < 10; i++) TestMod.Probe.Calculate(100 + i); await RWH.WaitFrames(5); " + DpaEntry);
        var d = Game.Out2(direct).Trim().Split('|');
        Cli.Check(int.Parse(d[0]) > 0 && d[1] == "0", "calls from exec continuations lie outside the profiled phase and are not counted (native gating)", "cycles>0, 0 entries", d);
        // In-phase calls through a foreign Harmony patch inside GameComponentTick.
        var inphase = await Game.Exec(DpaHead + DpaHook(10, "int") + " await RWH.WaitTicks(10); TestMod.Probe.Hold = RWH.DPA.Snapshot(); " + DpaEntry);
        var parts = Game.Last(inphase).Split('|');
        int cycles = int.Parse(parts[0]);
        Cli.Check(parts[1] == "1" && parts[2] == "Int32 Calculate(Int32)" && parts[3] == "10" && parts[4] == "1", "in-phase calls of Calculate(int) are measured with the exact MethodInfo", "…|1|Int32 Calculate(Int32)|10|1|…", parts);
        double avg = double.Parse(parts[5], System.Globalization.CultureInfo.InvariantCulture), total = double.Parse(parts[6], System.Globalization.CultureInfo.InvariantCulture);
        Cli.Check(total > 0 && Math.Abs(avg * cycles - total) <= Math.Max(0.05 * total, 0.0005), "AverageMs is TotalMs over all cycles including those without calls", $"avg*{cycles} ≈ total", $"{avg} * {cycles} vs {total}");
        // Repeated Start: refused with DPA_BUSY, history and targets untouched.
        await Game.ExecFail("DPA_BUSY", "RWH.DPA.Start(typeof(TestMod.Probe).GetMethod(\"Calculate\", new[] { typeof(int) })!, DpaMode.Update);");
        await Game.ExecFail("DPA_BUSY", "RWH.DPA.Start(typeof(TestMod.Probe).GetMethod(\"Calculate\", new[] { typeof(string) })!, DpaMode.Tick);");
        var kept = await Game.Exec("var s = RWH.DPA.Snapshot(); var calls = s.Entries.Count > 0 ? s.Entries[0].TotalCalls : -1; Console.WriteLine(s.Mode + \" \" + (s.Cycles > 0) + \" \" + s.Entries.Count + \" \" + calls);");
        var kp = Game.Out2(kept).Trim().Split(' ');
        Cli.Check(kp[0] == "Update" && kp[1] == "True", "after refused Starts the measurement continues unchanged (mode Update, cycles not reset)", "Update True …", kp);
        Cli.Note($"entries after the refused Starts: count={kp[2]} calls={kp[3]} (headless Update cycles run far faster than ticks, so the 10-call window may already be displaced)");
        // Snapshot independence: S1 is held; more cycles, Reset and Stop must not alter it.
        var s1Before = await Game.Exec("var s1 = (RWHRuntime.DpaSnapshot)TestMod.Probe.Hold!; Console.WriteLine($\"{s1.Mode}|{s1.Cycles}|{s1.Entries.Count}|{s1.Entries[0].TotalCalls}|{s1.Entries[0].TotalMs:F6}\");");
        string s1 = Game.Out2(s1Before).Trim();
        await Game.Exec("await RWH.WaitTicks(20);");
        var s2 = await Game.Exec("var s1 = (RWHRuntime.DpaSnapshot)TestMod.Probe.Hold!; var s2 = RWH.DPA.Snapshot(); Console.WriteLine($\"{s2.Cycles > s1.Cycles}|{s1.Cycles}|{s2.Cycles}|{s1.Entries.Count}\");");
        var s2p = Game.Out2(s2).Trim().Split('|');
        Cli.Check(int.Parse(s2p[2]) >= int.Parse(s2p[1]) && s2p[3] == "1", "a later snapshot reports the current window while the held snapshot keeps its cycle count and entry", "s2 >= s1, held entries 1", string.Join("|", s2p));
        Cli.Note(s2p[0] == "False" ? "Update ring already saturated at 2000 cycles in headless (frames far faster than ticks): Cycles cannot grow further" : "S2 shows more cycles than S1");
        // State survives a script exception and a cancelled script.
        await Cli.Fail("SCRIPT_ERROR", "exec", "throw new Exception(\"dpa-state\");");
        await Game.ExecFail("EXEC_TIMEOUT", "await Task.Delay(10000);", 2);
        await Game.WaitExecIdle();
        var survived = await Game.Exec("var s = RWH.DPA.Snapshot(); Console.WriteLine(s.Cycles > 0); try { RWH.DPA.Start(typeof(TestMod.Probe)); Console.WriteLine(\"start-accepted\"); } catch (RWHRuntime.RuntimeException e) { Console.WriteLine(e.Code); }");
        Cli.Equal("True\nDPA_BUSY\n", Game.Out2(survived), "the measurement survives script exception and cancellation (cycles kept, Start still refused)");
        // Reset: measurements cleared, instrumentation retained, Start still refused.
        var reset = await Game.Exec("RWH.DPA.Reset(); var s = RWH.DPA.Snapshot(); var held = (RWHRuntime.DpaSnapshot)TestMod.Probe.Hold!; Console.WriteLine(s.Cycles + \"|\" + s.Entries.Count + \"|\" + held.Cycles + \"|\" + s.Mode); try { RWH.DPA.Start(typeof(TestMod.Probe)); Console.WriteLine(\"start-accepted\"); } catch (RWHRuntime.RuntimeException e) { Console.WriteLine(e.Code); }");
        var rl = Game.Out2(reset).Split('\n', StringSplitOptions.RemoveEmptyEntries); var rp = rl[0].Split('|');
        Cli.Check(rp[0] == "0" && rp[1] == "0" && int.Parse(rp[2]) > 0 && rp[3] == "Update" && rl.Length > 1 && rl[1] == "DPA_BUSY", "Reset clears cycles and entries, keeps mode, measurement (Start still DPA_BUSY) and the held snapshot", "0|0|<n>|Update then DPA_BUSY", string.Join(" / ", rl));
        var again = await Game.Exec(DpaHead + DpaHook(0, "int") + " for (int i = 0; i < 5; i++) TestMod.Probe.Calculate(i); await RWH.WaitFrames(3); " + DpaEntry);
        Cli.Note($"direct calls after Reset (exec phase, natively gated): {Game.Out2(again).Trim()}");
        var hooked = await Game.Exec(DpaHead + DpaHook(5, "int") + " await RWH.WaitTicks(5); " + DpaEntry);
        var hp = Game.Last(hooked).Split('|');
        Cli.Check(hp[1] == "1" && hp[3] == "5", "after Reset the retained instrumentation measures new in-phase calls", "…|1|Int32 Calculate(Int32)|5|…", hp);
        // Stop: cleanup confirmed, foreign patch intact, immediate restart, no late cleanup.
        var stopped = await Game.Exec("await RWH.DPA.Stop(); " + DpaState + " var s = RWH.DPA.Snapshot(); Console.WriteLine($\"snapshot-after-stop {s.Cycles} {s.Entries.Count} held={((RWHRuntime.DpaSnapshot)TestMod.Probe.Hold!).Cycles}\");");
        string stoppedOut = Game.Out2(stopped);
        Cli.Check(stoppedOut.Contains("native profiling=False patched=False profiles=0 dpaPatches=[]", StringComparison.Ordinal), "Stop ends profiling, clears history and removes every DPA profiler Harmony patch", "profiling=False patched=False profiles=0 dpaPatches=[]", stoppedOut);
        Cli.Check(s1.Split('|')[1] == Regex.Match(stoppedOut, @"held=(\d+)").Groups[1].Value, "the held snapshot S1 is unchanged after more cycles, Reset and Stop", s1, stoppedOut);
        var foreign = await Game.Exec("await RWH.WaitTicks(5); var s = RWH.DPA.Snapshot(); Console.WriteLine($\"{TestMod.Probe.Calculate(1)}|{s.Entries.Count}\");");
        Cli.Equal("2|0\n", Game.Out2(foreign), "the game and the foreign patch keep working after Stop; nothing new is measured");
        var restart = await Game.Exec(DpaHead + "RWH.DPA.Start(typeof(TestMod.Probe).GetMethod(\"Calculate\", new[] { typeof(string) })!, DpaMode.Tick); " + DpaHook(3, "both") + " await RWH.WaitTicks(10); " + DpaEntry);
        var rs = Game.Last(restart);
        Cli.Check(rs.Contains("|Tick|") && rs.Split('|')[1] == "Tick", "immediately after Stop a new measurement with another target and mode starts without DPA_BUSY", "…|Tick", rs);
        Cli.Check(rs.Contains("Calculate(System.String)=3", StringComparison.Ordinal) && !rs.Contains("Calculate(Int32)", StringComparison.Ordinal), "the new measurement holds only the new target's data", "Calculate(System.String)=3 and no Calculate(Int32)", rs);
        Cli.Note($"restart measurement: {rs}");
        await Game.Exec("await RWH.DPA.Stop(); " + DpaUnhook);
        // Type and IEnumerable variants: what DPA makes of two overloads.
        var typeRun = await Game.Exec(DpaHead + "RWH.DPA.Start(typeof(TestMod.Probe)); await RWH.WaitFrames(10); " + DpaHook(3, "both") + " await RWH.WaitTicks(10); " + DpaState + " " + DpaEntry);
        Cli.Check(Game.Out2(typeRun).Contains("native profiling=True", StringComparison.Ordinal), "Start(Type) uses the native method selection and starts", Game.Out2(typeRun));
        string tr = Game.Last(typeRun);
        var trCalls = Regex.Match(tr, @"Calculate\([^)]*\)=(\d+)").Groups[1].Value;
        Cli.Check(tr.Contains("Calculate", StringComparison.Ordinal) && trCalls.Length > 0 && int.Parse(trCalls) >= 3, "Start(Type) defaults to Tick and measures the control type's methods called in-phase", "…Calculate…=N≥3", tr);
        Cli.Note($"Start(Type) native overload handling (combined or separate, longFormNames): {tr}");
        await Game.Exec("await RWH.DPA.Stop(); " + DpaUnhook);
        var linqRun = await Game.Exec(DpaHead + "var ms = typeof(TestMod.Probe).GetMethods().Where(m => m.Name == \"Calculate\").ToArray(); RWH.DPA.Start(ms, DpaMode.Update); await RWH.WaitFrames(10); " + DpaHook(3, "both") + " await RWH.WaitTicks(10); " + DpaState + " " + DpaEntry);
        string lr = Game.Last(linqRun);
        var lrCycles = int.Parse(lr.Split('|')[0]);
        var lrCalls = Regex.Matches(lr, @"Calculate\([^)]*\)=(\d+)").Select(m => int.Parse(m.Groups[1].Value)).ToArray();
        Cli.Check(lr.Contains("Calculate", StringComparison.Ordinal) && lrCalls.Sum() >= 3, "Start(IEnumerable<MethodInfo>) instruments the exact LINQ selection and measures the in-phase calls", "Calculate…=N≥3 in Update mode", lr);
        Cli.Note($"Start(IEnumerable<MethodInfo>): DPA reports {lrCalls.Length} entry/entries for two overloads ({lr}) — overloads {(lrCalls.Length == 1 ? "are merged natively into one entry" : "are kept separate")}; cycles={lrCycles}");
        // Ring window: a call in cycle one is still reported at 2000 completed cycles and evicted after 2001.
        await Game.Exec("await RWH.DPA.Stop(); " + DpaUnhook + " Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;");
        var ring0 = await Game.Exec(DpaHead + "var m = typeof(TestMod.Probe).GetMethod(\"Calculate\", new[] { typeof(int) })!; RWH.DPA.Start(m, DpaMode.Tick); " + DpaHook(1, "int") + " await RWH.WaitTicks(3); " + DpaEntry);
        var r0 = Game.Last(ring0).Split('|');
        var ring1 = await Game.Exec("await RWH.WaitTicks(Math.Max(0, 2000 - RWH.DPA.Snapshot().Cycles)); " + DpaEntry, 120);
        var r2 = Game.Out2(ring1).Trim().Split('|');
        var ring2 = await Game.Exec("await RWH.WaitTicks(3); " + DpaEntry, 60);
        var r3 = Game.Out2(ring2).Trim().Split('|');
        Cli.Check(r0[3] == "1" && r2[0] == "2000" && r2[3] == "1", "the cycle-one call is still inside the window at 2000 completed cycles", "…|2000|…|1", $"{string.Join("|", r0)} / {string.Join("|", r2)}");
        Cli.Check(r3[0] == "2000" && r3[3] == "", "after cycle 2001 the oldest cycle is displaced and the call leaves the statistics", "2000 and no Calculate entry", string.Join("|", r3));
        var final = await Game.Exec("await RWH.DPA.Stop(); " + DpaUnhook + DpaState);
        Cli.Check(Game.Out2(final).Contains("profiles=0 dpaPatches=[]", StringComparison.Ordinal), "final Stop leaves DPA clean", Game.Out2(final));
        var stopRun = await Cli.Call("stop");
        Cli.Check((string?)stopRun["state"] == "finished", "stop finishes the Run", stopRun);
        Game.Audit(n);
        // 3. A new process starts fresh.
        var runB = await Game.Run("profiling", "-quicktest");
        long b = Game.Number(runB);
        var fresh = await Game.Exec("var s = RWH.DPA.Snapshot(); Console.WriteLine($\"{s.Cycles} {s.Entries.Count}\"); RWH.DPA.Start(typeof(TestMod.Probe).GetMethod(\"Calculate\", new[] { typeof(int) })!); await RWH.WaitFrames(3); var t = RWH.DPA.Snapshot(); Console.WriteLine($\"{t.Mode} {t.Entries.Count}\"); await RWH.DPA.Stop();");
        Cli.Equal("0 0\nTick 0\n", Game.Out2(fresh), "a new game process has no previous measurement and Start is accepted");
        await Cli.Call("stop");
        Game.Audit(b);
        Cli.Note("MANUAL: a measurement started through the DPA window and a simulated cleanup failure (DPA_CLEANUP_FAILED) are not driven by the suite; see result.md.");
    }

    // ---------------------------------------------------------------- game/diagnosis
    public static async Task GameDiagnosis()
    {
        Game.Mount();
        var run = await Game.Run("default");
        long n = Game.Number(run);
        string log = (string?)run["log"] ?? "";
        var ok = await Game.Exec("Console.WriteLine(TestMod.Probe.Calculate(1));");
        Cli.Equal("2\n", Game.Out2(ok), "the test mod's checks succeed");
        var report = await Game.Exec("TestMod.Probe.ReportError(); Console.WriteLine(\"reported\");");
        Cli.Equal("reported\n", Game.Out2(report), "the control exception is reported by the test mod while exec succeeds");
        var live = await Stand.Status();
        string player = Stand.Text(Game.RunLog(n));
        Cli.Check(player.Contains("RWH_TEST_EXCEPTION", StringComparison.Ordinal) && (string?)live["log"] == log, "the exception is already readable in this Run's Player.log while the game runs, and status names that file", log, live["log"]);
        var stream = await Game.Exec("Console.WriteLine(\"still-alive\");");
        Cli.Equal("still-alive\n", Game.Out2(stream), "the game and the Runtime keep working after the logged exception");
        var stop = await Cli.Call("stop");
        Cli.Check((string?)stop["state"] == "finished" && stop["exitCode"]?.ToString() == "0" && (string?)stop["log"] == log, "the technical result stays finished / exitCode 0 with the same log path", "finished 0 " + log, stop);
        var errors = Game.Audit(n, "RWH_TEST_EXCEPTION");
        int count = errors.Count(l => l.Contains("RWH_TEST_EXCEPTION", StringComparison.Ordinal));
        Cli.Equal(1, count, "exactly one control exception is in Player.log");
        string playerFinal = Stand.Text(Game.RunLog(n));
        Cli.Check(playerFinal.Contains("at TestMod.Probe.ReportError()", StringComparison.Ordinal), "Player.log keeps the stack trace of the control exception", "at TestMod.Probe.ReportError()");
        var status = await Stand.Status();
        Cli.Check(status["runError"]?.GetValue<string>() is null && (string?)status["state"] == "finished", "the log content does not alter the Run's technical state", status);
        Cli.Note($"evidence: {Stand.At(Game.RunLog(n))}");
    }

    // ---------------------------------------------------------------- game/development
    public static async Task GameDevelopment()
    {
        string dev = Stand.ScenarioAt("devmod"), src = Path.Combine(dev, "Marker.cs"), proj = Path.Combine(dev, "Dev.csproj"), dll = Path.Combine(dev, "Assemblies", "Dev.dll");
        Directory.CreateDirectory(Path.Combine(dev, "About")); Directory.CreateDirectory(dev);
        File.WriteAllText(Path.Combine(dev, "About", "About.xml"), "<ModMetaData><name>RWH Dev Mod</name><author>E2E</author><packageId>rwh.dev</packageId><supportedVersions><li>1.7</li></supportedVersions></ModMetaData>");
        File.WriteAllText(proj, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputPath>Assemblies/</OutputPath>
                <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
                <GenerateDependencyFile>false</GenerateDependencyFile>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Krafs.Rimworld.Ref" Version="1.7.5028-unstable" PrivateAssets="all" />
              </ItemGroup>
            </Project>
            """);
        void Source(string value) => File.WriteAllText(src, $"namespace DevMod {{ public static class Marker {{ public const string Value = \"{value}\"; public static string Describe() => Value + \":\" + Verse.Current.ProgramState; }} }}");
        int Build(string expected, out string output)
        {
            Source(expected);
            if (File.Exists(dll)) File.Delete(dll);
            return Game.Dotnet($"build {Game.Quote(proj)} -m:1 --disable-build-servers", dev, out output);
        }
        int code = Build("v1", out string output);
        Cli.Require(code == 0 && File.Exists(dll), "the test mod is rebuilt with the build tools of the host", "dotnet build exit 0", output);
        string yaml = $$"""
            mods:
              rwh.test:
                path: {{Game.TestMod}}
                exclude: [obj/, bin/]
              rwh.dev:
                path: {{dev}}
                exclude: [obj/]
            profiles:
              default: [rwh.test, rwh.dev]
            hooks:
              beforeRun:
                - if [ -s {{Stand.Q(Path.Combine(dev, "Assemblies", "Dev.dll"))}} ]; then echo dep-ok; else echo dep-missing; fi
              afterStop:
                - echo after-ok
            timeouts:
              run: 180
              stop: 15

            """;
        Game.Mount(yaml);
        var run = await Game.Run("default");
        long n = Game.Number(run);
        string rwhLog = $".rwh/runs/{n:D4}/logs/rwh.log";
        string beforeOut = Regex.Match(Stand.Text(rwhLog), @"beforeRun\[0\] stdout (dep-\w+)").Groups[1].Value;
        Cli.Check(beforeOut == "dep-ok", "beforeRun reaches the dependency DLL at its declared location (p-rwh development; local path mod, synced into working Mods only after beforeRun — s-mod-manager.stages)", "dep-ok", beforeOut.Length > 0 ? beforeOut : Stand.Text(rwhLog)[..Math.Min(600, Stand.Text(rwhLog).Length)]);
        var v1 = await Game.Exec("Console.WriteLine(DevMod.Marker.Describe());");
        Cli.Check(Game.Out2(v1).StartsWith("v1:", StringComparison.Ordinal), "the first build is loaded in this Run", "v1:…", Game.Out2(v1));
        code = Build("v2", out output);
        Cli.Require(code == 0, "rebuild with a changed constant", output);
        var still = await Game.Exec("Console.WriteLine(DevMod.Marker.Describe());");
        Cli.Equal("v1:Entry\n", Game.Out2(still).TrimEnd() + "\n", "a rebuilt mod does not change the running session (no hot reload)");
        var modCopy = Stand.At(".rwh/game/RimWorld/Mods/rwh.dev/Assemblies/Dev.dll");
        Cli.Note($"project copy of the mod: {modCopy} size {new FileInfo(modCopy).Length} (built {File.GetLastWriteTime(modCopy):O})");
        var stop = await Cli.Call("stop");
        Cli.Check((string?)stop["state"] == "finished" && Stand.Text(rwhLog).Contains("afterStop[0] stdout after-ok", StringComparison.Ordinal), "stop runs afterStop", stop);
        var run2 = await Game.Run("default");
        long n2 = Game.Number(run2);
        var v2 = await Game.Exec("Console.WriteLine(DevMod.Marker.Describe());");
        Cli.Equal("v2:Entry\n", Game.Out2(v2), "the next run shows the new behaviour");
        await Cli.Call("stop");
        Game.Audit(n); Game.Audit(n2);
    }

    // ---------------------------------------------------------------- game/collaboration
    public static async Task GameCollaboration()
    {
        Game.Mount();
        var run = await Game.Run("default");
        long n = Game.Number(run);
        string log = Game.RunLog(n);
        // Live log: what the game logs now is readable from the host while the Run is open.
        long before = new FileInfo(Stand.At(log)).Length;
        var marker = await Game.Exec("Log.Message(\"RWH_LIVE_MARKER_1\"); await RWH.WaitFrames(3); Console.WriteLine(\"logged\");");
        var liveSw = Stopwatch.StartNew(); bool seen = false;
        while (liveSw.ElapsedMilliseconds < 20000 && !(seen = File.Exists(Stand.At(log)) && Stand.Text(log).Contains("RWH_LIVE_MARKER_1", StringComparison.Ordinal))) await Task.Delay(100);
        long after = new FileInfo(Stand.At(log)).Length;
        Cli.Check(Game.Out2(marker) == "logged\n" && seen && after > before, "Player.log is readable live from the host while the game runs", "marker visible while the Run is open", $"{before} → {after} bytes after {liveSw.ElapsedMilliseconds} ms");
        Cli.Note($"Player.log flush latency observed: {liveSw.ElapsedMilliseconds} ms");
        // A long script, status and a second client in parallel.
        var long_ = await Cli.Background("exec", "--timeout", "60", "Console.WriteLine(\"live-1\"); Log.Message(\"RWH_LONG_START\"); await Task.Delay(4000); Console.WriteLine(\"live-2\"); Log.Message(\"RWH_LONG_END\");");
        await Task.Delay(1500);
        var status = await Stand.Status();
        var player = Stand.Text(log);
        var second = await Cli.Fail("EXEC_BUSY", "exec", "Console.WriteLine(\"second\");");
        var liveTail = Game.ShellTail(log);
        Cli.Check((string?)status["execState"] == "running" && (bool?)status["responsive"] == true && (bool?)status["busy"] == true, "status in parallel shows the same session: running script, responsive, busy", status);
        Cli.Check(player.Contains("RWH_LIVE_MARKER_1", StringComparison.Ordinal), "the host sees an earlier marker in the live log while a script is still running", "marker 1 present", liveTail);
        Cli.Note(player.Contains("RWH_LONG_END", StringComparison.Ordinal) ? "LONG_END already flushed (flush faster than 1.5 s)" : "LONG_END not yet in the file after 1.5 s (buffered flush)");
        var plain = await Cli.Plain("status");
        Cli.Check(plain.Code == 0 && plain.Stdout.Contains(log, StringComparison.Ordinal), "a human's plain `rwh status` points at the same live log", plain.Stdout);
        var done = await long_.Result();
        Cli.Check(done.Code == 0 && done.Stdout.Contains("live-1") && done.Stdout.Contains("live-2"), "the long script delivers both markers to its own client only", done.Stdout);
        await Game.WaitExecIdle();
        bool ended = false; var endSw = Stopwatch.StartNew();
        while (endSw.ElapsedMilliseconds < 20000 && !(ended = Stand.Text(log).Contains("RWH_LONG_END", StringComparison.Ordinal))) await Task.Delay(100);
        Cli.Check(ended, "the live log receives the script's end marker while the game keeps running", "RWH_LONG_END in Player.log", $"{endSw.ElapsedMilliseconds} ms");
        var update = await Game.Exec("TestMod.Probe.Open(); Console.WriteLine(Find.WindowStack.Windows.Count);");
        var observed = await Game.Exec("Console.WriteLine($\"{Find.WindowStack.Windows.Count} {TestMod.Probe.MainThreadId != 0}\");");
        Cli.Check(Game.Out2(update).Trim() == Game.Out2(observed).Split(' ')[0], "state changed by one client is observed by the next call (shared session)", Game.Out2(observed));
        var stop = await Cli.Call("stop");
        Cli.Check((string?)stop["state"] == "finished" && (string?)stop["log"] == log, "stop names the same log", stop);
        var final = new FileInfo(Stand.At(log)).Length;
        await Task.Delay(500);
        Cli.Check(new FileInfo(Stand.At(log)).Length == final, "Player.log is complete and closed after exit", final, new FileInfo(Stand.At(log)).Length);
        Game.Audit(n);
        Cli.Note("MANUAL (human half of the acceptance criterion): a person at the window plays or reproduces a problem while the agent runs `rwh status` / reads Player.log of the same Run; the automated half above covers the agent's side.");
    }

    // ---------------------------------------------------------------- game/portability
    public static async Task GamePortability()
    {
        // One manifest for both OSes: relative mod path, hooks delegated to scripts, no shell-specific text.
        string rel = Path.GetRelativePath(Cli.Project, Game.TestMod).Replace('\\', '/');
        string yaml = $$"""
            mods:
              rwh.test:
                path: {{rel}}
                exclude: [obj/, bin/]
            profiles:
              default: [rwh.test]
            hooks:
              beforeRun:
                - python scripts/hook.py before
              afterStop:
                - python scripts/hook.py after
            timeouts:
              run: 180
              stop: 15

            """;
        Game.Mount(yaml);
        Directory.CreateDirectory(Stand.At("scripts"));
        File.WriteAllText(Stand.At("scripts/hook.py"), """
            import os, platform, sys
            phase = sys.argv[1]
            os.makedirs("hooks", exist_ok=True)
            with open(f"hooks/{phase}.txt", "w", encoding="utf-8") as f:
                f.write(platform.system() + "\n" + os.getcwd() + "\n")
            print("hook-" + phase + " " + platform.system())
            """);
        string manifest = Stand.Text("rwh.yaml");
        Cli.Check(!manifest.Contains("/bin/sh") && !manifest.Contains("cmd.exe") && !manifest.Contains(":\\") && !Path.IsPathFullyQualified(rel), "the shared manifest carries no OS-specific paths or shells", rel, manifest);
        // Game path is local: the stand was initialised from the host's installation; the source is recorded per machine.
        var init = await Cli.Call("init");
        Cli.Check((string?)init["source"] == "local" && (string?)init["version"] == "1.7.5028", "init on this machine keeps the locally selected game source", "local 1.7.5028", init);
        var run = await Game.Run("default");
        long n = Game.Number(run);
        var probe = await Game.Exec("Console.WriteLine($\"{Current.ProgramState} {TestMod.Probe.Calculate(1)}\");");
        Cli.Equal("Entry 2\n", Game.Out2(probe), "the relative mod path resolves to the same test mod on this OS");
        string rwhLog = Stand.Text($".rwh/runs/{n:D4}/logs/rwh.log");
        string os = OperatingSystem.IsWindows() ? "Windows" : "Linux";
        Cli.Check(rwhLog.Contains($"beforeRun[0] stdout hook-before {os}", StringComparison.Ordinal) && rwhLog.Contains("beforeRun[0] exit=0", StringComparison.Ordinal), "beforeRun ran the portable hook on the host shell", $"hook-before {os}", rwhLog[..Math.Min(500, rwhLog.Length)]);
        string before = Stand.Text("hooks/before.txt");
        Cli.Check(before.StartsWith(os) && before.Contains(Stand.Project, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal), "the hook ran from the project root on this OS", before, Stand.Project);
        var stop = await Cli.Call("stop");
        Cli.Check((string?)stop["state"] == "finished" && Stand.Text($".rwh/runs/{n:D4}/logs/rwh.log").Contains($"afterStop[0] stdout hook-after {os}", StringComparison.Ordinal) && File.Exists(Stand.At("hooks/after.txt")), "afterStop ran the portable hook after the game", stop);
        File.WriteAllText(Stand.ScenarioAt("MANUAL-WINDOWS.md"), $"""
            # game/portability — Windows half (manual, not executed by the Linux run)

            Copy this scenario's project directory (`{Stand.Project}`) with `rwh.yaml`, `scripts/hook.py` and `hooks/` to the Windows machine
            together with the test mod (`tests/TestMod`, keep the relative path `{rel}` or adjust nothing else) and a published `rwh-win-x64.exe`.

            ```
            set RWH_GAME_PATH=<RimWorld installation directory on Windows>
            rwh-win-x64.exe init --json
            rwh-win-x64.exe run --json
            rwh-win-x64.exe exec "Console.WriteLine(Current.ProgramState + \" \" + TestMod.Probe.Calculate(1));"
            rwh-win-x64.exe status --json
            rwh-win-x64.exe stop --json
            ```

            Expected: `rwh.yaml` unchanged; `hooks/before.txt` and `hooks/after.txt` contain `Windows` and the project root;
            `.rwh/runs/<N>/logs/rwh.log` has `beforeRun[0] stdout hook-before Windows` and `afterStop[0] stdout hook-after Windows`;
            exec prints `Entry 2`; stop is `finished` with exitCode 0. Python must be on PATH (the hook is a plain script name, as in the spec example).
            """);
        Game.Audit(n);
        Cli.Note($"Linux half executed; Windows half documented in {Stand.ScenarioAt("MANUAL-WINDOWS.md")} (not run on this host).");
    }
}
