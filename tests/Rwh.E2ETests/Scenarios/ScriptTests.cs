// parents: @.frostline/graph/m-runtime-bootstrap.xml, @.frostline/graph/s-scripting.xml, @.frostline/graph/m-runtime-server.xml, @.frostline/graph/m-runtime-client.xml, @.frostline/graph/m-recovery.xml, @.frostline/graph/s-testing.xml
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Game = Rwh.E2ETests.GameFixture;

namespace Rwh.E2ETests;

// Script execution and recovery on the real game: the stand-in has no Runtime, so every
// check that needs a running RWH Runtime lives here.
public static class ScriptTests
{
    // ------------------------------------------------------------------ exec basics
    // scenario: exec/basic
    // summary: stdout/stderr, plain streaming, stdin/--file, imports, EXEC_BUSY, --timeout 0
    // requires: cli sandbox game
    // serial: real game timing windows
    // timeout: 300
    // verifies: m-runtime-bootstrap.logging, m-runtime-server.isolation, m-runtime-server.slot, m-script-output.delivery, m-compilation.imports, m-compilation.import-check, m-script-sources.paths
    public static async Task GameExecBasic()
    {
        await Game.Mount();
        var debug = Environment.GetEnvironmentVariable("RWH_DEBUG");
        Environment.SetEnvironmentVariable("RWH_DEBUG", "1");
        try { await Game.Run(); }
        finally { Environment.SetEnvironmentVariable("RWH_DEBUG", debug); }
        var log = Stand.Text(".rwh/runs/0001/logs/rwh.log");
        Cli.Check(log.Contains("Runtime [RuntimeServer:Start][INFO] runtime.start ", StringComparison.Ordinal),
            "debug logging reaches the Run log during Runtime startup", "runtime.start", Cli.Truncate(log, 300));
        var burst = await Cli.Call("exec", """
            if (System.Environment.GetEnvironmentVariable("RWH_TOKEN") != null) throw new Exception("Game token still present");
            for (int i=0; i<20000; i++) Console.Write('x');
            """);
        Cli.Equal(new string('x',20000), (string?)burst["stdout"], "short writes are delivered without overflow");
        var hello = await Cli.Call("exec", "Console.WriteLine(\"42\");");
        Cli.Equal("42" + Stand.Nl, (string?)hello["stdout"], "explicit stdout");
        Cli.Equal("", (string?)hello["stderr"], "stderr is present and empty");
        Cli.Check(!hello.ContainsKey("error") && !hello.ContainsKey("run"), "exec JSON has only stdout and stderr", hello);
        var err = await Cli.Call("exec", "Console.Error.Write(\"e\");");
        Cli.Equal("", (string?)err["stdout"], "stdout stays empty");
        Cli.Equal("e", (string?)err["stderr"], "stderr without newline is exact");
        var plain = await Cli.Plain("exec", "Console.WriteLine(\"plain\"); Console.Error.Write(\"err\");");
        Cli.Check(plain.Code == 0 && plain.Stdout == "plain" + Stand.Nl && plain.Stderr == "err", "plain mode streams once without JSON", "plain\\n / err", plain);
        var verbose = await Cli.Plain("-v", "exec", "Console.WriteLine(\"plain\"); Console.Error.Write(\"err\");");
        // The compiling stage appears only after its 300 ms delay; acceptance detail is unconditional with -v.
        Cli.Check(verbose.Code == 0 && verbose.Stdout == "plain" + Stand.Nl && verbose.Stderr.Contains("accepted, remainingMs", StringComparison.Ordinal) && verbose.Stderr.EndsWith("err", StringComparison.Ordinal) &&
                verbose.Stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries).All(l => l.StartsWith("• compiling", StringComparison.Ordinal) || l.StartsWith("exec in ", StringComparison.Ordinal) || l.StartsWith("accepted", StringComparison.Ordinal) || l == "err"),
            "exec is silent without -v; with -v only verbose detail precedes the script's stderr", "exec in …, accepted …, then err", verbose);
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
        var api = await Cli.Call("exec", "Console.WriteLine(RwhRuntime.Rwh.CancellationToken.IsCancellationRequested); await Rwh.WaitFrames(3); Console.WriteLine(typeof(Verse.Find).Name);");
        Cli.Equal("False" + Stand.Nl + "Find" + Stand.Nl, (string?)api["stdout"], "default imports and RWH primitives are available");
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
    // scenario: exec/errors
    // summary: COMPILE_ERROR, SCRIPT_ERROR with partial output, #r refused before transmission
    // requires: cli sandbox game
    // timeout: 300
    // verifies: m-compilation.diagnostics, s-runtime.errors, m-runtime-client.partial-output, m-script-sources.closed-set
    public static async Task GameExecErrors()
    {
        await Game.Mount();
        await Game.Run();
        var compile = await Cli.Fail("COMPILE_ERROR", "exec", "Console.WriteLine(1+);");
        Cli.Check(((string?)compile["message"])!.Contains("error CS", StringComparison.Ordinal) && ((string?)compile["message"])!.Contains(".csx(", StringComparison.Ordinal) && Regex.IsMatch((string)compile["message"]!, @"\(\d+,\d+\)"),
            "compile error carries file, line, column and compiler code", "file.csx(line,col): error CSxxxx", compile["message"]);
        Cli.Check(compile["stdout"]!.GetValue<string>() == "" && compile["stderr"]!.GetValue<string>() == "", "after acceptance stdout and stderr are present even when empty (m-output.streams)", compile);
        var script = await Cli.Fail("SCRIPT_ERROR", "exec", "throw new Exception(\"boom-checks\");");
        Cli.Check(((string?)script["message"])!.Contains("boom-checks", StringComparison.Ordinal), "runtime error carries the exception", script["message"], script);
        var output = await Cli.Fail("SCRIPT_ERROR", "exec", "Console.WriteLine(\"before\"); throw new Exception(\"after-output\");");
        Cli.Equal("before" + Stand.Nl, (string?)output["stdout"], "output before the error is kept");
        var reference = await Cli.Fail("COMPILE_ERROR", "exec", "#r \"System.Data\"");
        Cli.Check(((string?)reference["message"])!.Contains("#r", StringComparison.Ordinal) && string.IsNullOrEmpty((string?)reference["stdout"]) && string.IsNullOrEmpty((string?)reference["stderr"]), "#r is refused by the CLI before transmission: no script output", reference["message"]);
        var both = await Cli.Fail("SCRIPT_ERROR", "exec", "Console.Error.Write(\"w\"); Console.Write(\"o\"); throw new Exception(\"x\");");
        Cli.Equal("o", (string?)both["stdout"], "stdout kept on error");
        Cli.Equal("w", (string?)both["stderr"], "stderr kept on error");
        await Cli.Call("stop");
    }

    // ------------------------------------------------------------------ exec timeout and cancellation
    // scenario: exec/timeout
    // summary: EXEC_TIMEOUT returns collected output, cancelling state, EXEC_BUSY until finished
    // requires: cli sandbox game
    // serial: real game timing windows
    // timeout: 300
    // verifies: m-script-execution.clock, m-runtime-server.transitions, m-runtime-client.deadline
    public static async Task GameExecTimeout()
    {
        await Game.Mount();
        await Game.Run();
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
        var next = await Cli.Call("exec", "Console.WriteLine(RwhRuntime.Rwh.CancellationToken.IsCancellationRequested);");
        Cli.Equal("False" + Stand.Nl, (string?)next["stdout"], "the next exec gets an independent token");
        var swCoop = Stopwatch.StartNew();
        var cancelled = await Cli.Fail("EXEC_TIMEOUT", "exec", "--timeout", "2", "Console.Write(\"c\"); await Task.Delay(5000, RwhRuntime.Rwh.CancellationToken); await Task.Delay(5000, RwhRuntime.Rwh.CancellationToken);");
        swCoop.Stop();
        Cli.Equal("c", (string?)cancelled["stdout"], "cooperative script: output collected before the deadline");
        // The script's two token-aware delays take 10 s in total; cooperative cancellation (07.25)
        // must end it at the 2 s deadline instead of letting it run to the end. The bound leaves
        // room for slower process startup on Windows while still far below the uncancelled run.
        Cli.Check(swCoop.ElapsedMilliseconds < 6000, "cooperative cancellation ends the script at the deadline (07.25)", "< 6 s (uncancelled 10 s)", $"{swCoop.ElapsedMilliseconds} ms");
        await Stand.WaitExecIdle(10000);
        var released = await Cli.Call("status");
        Cli.Equal("\"idle\"", released["execState"]?.ToJsonString(), "after a cancelled cooperative script the exec slot is idle again (07.20)");
        var nextToken = await Cli.Call("exec", "Console.WriteLine(RwhRuntime.Rwh.CancellationToken.IsCancellationRequested);");
        Cli.Equal("False" + Stand.Nl, (string?)nextToken["stdout"], "the exec after a cancelled one gets an independent token (07.25)");
        await Stand.WaitExecIdle(10000);
        var stop = await Cli.Call("stop");
        Cli.Equal("\"finished\"", stop["state"]?.ToJsonString(), "the session stopped normally after timeouts");
    }

    // ------------------------------------------------------------------ #load source set
    // scenario: exec/sources
    // summary: #load relative/absolute/outside project, cwd base, missing and cyclic sources
    // requires: cli sandbox game
    // timeout: 300
    // verifies: m-script-sources.paths, m-script-sources.collection, m-script-sources.external
    public static async Task GameExecSources()
    {
        await Game.Mount();
        await Game.Run();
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
        Stand.Write("lib/deep.csx", "#load \"nowhere.csx\"\n");
        var deepMissing = await Cli.Fail("SOURCE_READ_FAILED", "exec", "#load \"lib/deep.csx\"");
        Cli.Check(((string?)deepMissing["message"])!.Contains("nowhere.csx", StringComparison.Ordinal) && ((string?)deepMissing["message"])!.Contains("deep.csx", StringComparison.Ordinal), "unavailable nested source reports path and including file", deepMissing["message"]);
        Stand.Write("a.csx", "#load \"b.csx\"\n");
        Stand.Write("b.csx", "#load \"a.csx\"\n");
        var cycle = await Cli.Fail("SOURCE_READ_FAILED", "exec", "--file", "a.csx");
        Cli.Check(((string?)cycle["message"])!.Contains("cyclic", StringComparison.Ordinal), "cyclic #load is refused", cycle["message"]);
        await Cli.Fail("SOURCE_READ_FAILED", "exec", "#load \"lib\"");
        var refusedState = await Stand.Status();
        Cli.Check((string?)refusedState["execState"] == "idle", "no refused source set reached the runtime (exec slot stayed idle)", "idle", refusedState["execState"]);
        var after = await Cli.Call("exec", "Console.WriteLine(\"still\");");
        Cli.Equal("still" + Stand.Nl, (string?)after["stdout"], "the session is usable after source errors");
        await Cli.Call("stop");
    }

    // ---------------------------------------------------------------- Ctrl+C during exec
    // scenario: exec/interrupt
    // summary: Ctrl+C during exec: exit 130 INTERRUPTED with the output so far, cancellation reaches the script, the game stays running
    // requires: cli sandbox game
    // serial: real game timing windows
    // timeout: 300
    // verifies: m-output.exit, m-script-execution.token-scope, m-runtime-client.deadline
    public static async Task ExecInterrupt()
    {
        if (OperatingSystem.IsWindows()) { Cli.Skip("Ctrl+C checks need a POSIX signal and run on Linux only"); return; }
        await Game.Mount();
        await Game.Run();
        using var exec = Cli.Interruptible(Stand.Project, "--json", "exec", "Console.Write(\"s\"); await Task.Delay(8000); Console.Write(\"e\");");
        var stdout = exec.StandardOutput.ReadToEndAsync(); var stderr = exec.StandardError.ReadToEndAsync();
        await Task.Delay(1500);
        bool exited = false;
        for (int attempt = 0; attempt < 20 && !exited; attempt++) { Cli.Signal(exec.Id, "INT"); exited = exec.WaitForExit(500); }
        string text = await stdout;
        Cli.Check(exited && exec.ExitCode == 130 && (string?)JsonNode.Parse(text.Trim())?["error"] == "INTERRUPTED" && (string?)JsonNode.Parse(text.Trim())?["stdout"] == "s",
            "Ctrl+C during exec exits 130 with INTERRUPTED and the output so far", "130, stdout \"s\"", $"exit {exec.ExitCode}: {text} {await stderr}");
        string? state = await Stand.WaitExecState(["cancelling", "idle"], 5000);
        Cli.Check(state == "cancelling", "status shows cancelling while the interrupted script finishes", "cancelling", state);
        Cli.Check(await Stand.WaitExecIdle(15000), "execState returns to idle after the cancelled script", "idle");
        var status = await Stand.Status();
        Cli.Check((string?)status["state"] == "running" && (bool?)status["busy"] == true, "the game keeps running after the interrupted script", status);
        var stop = await Cli.Call("stop");
        Cli.Check((string?)stop["state"] == "finished" && stop["exitCode"]?.ToString() == "0", "stop finishes the Run with exitCode 0", stop);
    }

    // ---------------------------------------------------------------- supervisor crash with a live game
    // scenario: game/recovery
    // summary: SIGKILL to the supervisor with a live game: the next status recovers the same Run, exec and stop work
    // requires: cli sandbox game
    // serial: real game timing windows
    // timeout: 300
    // verifies: m-recovery.claim, m-recovery.resume, m-recovery.fault-injection
    public static async Task GameRecovery()
    {
        await Game.Mount();
        var run = await Game.Run();
        long n = Game.Number(run);
        var identity = Stand.Run()!;
        int owner = identity["owner"]!.GetValue<int>();
        var before = await Game.Exec("Console.WriteLine(Current.ProgramState);");
        Cli.KillProcessOnly(owner);
        await Task.Delay(300);
        var status = await Stand.Status();
        Cli.Check(Game.Number(status) == n && (string?)status["state"] == "running" && (bool?)status["busy"] == true && (bool?)status["ready"] == true && (bool?)status["responsive"] == true,
            "status after the supervisor crash recovers the same live Run", $"run {n} running busy ready responsive", status);
        Cli.Check(Stand.Run()!["owner"]!.GetValue<int>() is { } replacement && replacement > 0 && replacement != owner, "a replacement supervisor owns the Run", owner, Stand.Run());
        Cli.Check(Stand.Text($".rwh/runs/{n:D4}/logs/rwh.log").Contains("Recovering", StringComparison.Ordinal), "rwh.log records the recovery", "Recovering");
        var after = await Game.Exec("Console.WriteLine(Current.ProgramState);");
        Cli.Check(Game.Out2(after) == Game.Out2(before), "exec works in the recovered session", Game.Out2(before), Game.Out2(after));
        var stop = await Cli.Call("stop");
        Cli.Check(Game.Number(stop) == n && (string?)stop["state"] == "finished" && (string?)stop["reason"] == "stopped", "stop finishes the recovered Run", stop);
        Cli.Check(Stand.RunNumbers().SequenceEqual([n]) && Stand.LatestTarget() == n.ToString("D4"), "recovery does not allocate a new Run", Stand.LatestTarget());
        Game.Audit(n);
    }

    // ---------------------------------------------------------------- sandbox denials through exec
    // scenario: game/isolation
    // summary: from a script in the real game: control file, project manifest, stand state and the host outside the stand are inaccessible; the stand and redirected temp stay writable
    // requires: cli sandbox game
    // timeout: 300
    // verifies: s-testing.isolation-tests, s-sandbox.denials
    public static async Task GameIsolation()
    {
        await Game.Mount();
        Stand.WriteScenario("control.txt", "control-content");
        string control = Stand.ScenarioAt("control.txt");
        string outside = Stand.ScenarioAt("outside");
        Directory.CreateDirectory(outside);
        var run = await Game.Run();
        long n = Game.Number(run);
        var denied = await Game.Exec($"Console.WriteLine($\"{{System.IO.File.Exists({Stand.Quote(control)})}}|{{System.IO.File.Exists({Stand.Quote(Stand.At("rwh.yaml"))})}}|{{System.IO.File.Exists({Stand.Quote(Stand.At(".rwh/state/run.json"))})}}|{{System.IO.Directory.Exists({Stand.Quote(outside)})}}\");");
        Cli.Equal("False|False|False|False\n", Game.Out2(denied), "a script cannot read the control file, rwh.yaml, run.json or a directory outside the stand");
        var writeDenied = await Game.Exec($"string r; try {{ System.IO.File.WriteAllText({Stand.Quote(control)}, \"changed\"); r = \"written\"; }} catch (Exception e) {{ r = e.GetType().Name; }} try {{ System.IO.Directory.CreateDirectory({Stand.Quote(Path.Combine(outside, "new"))}); r += \"|created\"; }} catch (Exception e) {{ r += \"|\" + e.GetType().Name; }} Console.WriteLine(r);");
        // Inside the sandbox the hidden path may be creatable in its private mount view; the
        // denial that matters is on the host: the existing file is untouched and nothing appears.
        Cli.Check(!Game.Out2(writeDenied).Contains("written", StringComparison.Ordinal) && !Directory.Exists(Path.Combine(outside, "new")), "a script cannot change anything outside the stand: the control file is not written and no directory appears on the host", "not written, no outside/new on the host", Game.Out2(writeDenied));
        var allowed = await Game.Exec("string r; try { System.IO.File.WriteAllText(\"artifact.txt\", \"ok\"); r = System.IO.File.ReadAllText(\"artifact.txt\"); } catch (Exception e) { r = e.GetType().Name; } try { string t = System.IO.Path.Combine(System.IO.Path.GetTempPath(), \"t\"); System.IO.File.WriteAllText(t, \"ok\"); r += \"|\" + System.IO.File.Exists(t); } catch (Exception e) { r += \"|\" + e.GetType().Name; } Console.WriteLine(r);");
        Cli.Equal("ok|True\n", Game.Out2(allowed), "the stand's working directory and redirected temp stay writable");
        var stop = await Cli.Call("stop");
        Cli.Check((string?)stop["state"] == "finished", "stop finishes the Run", stop);
        Cli.Check(File.ReadAllText(control).Trim() == "control-content", "the control file is unchanged", "control-content", File.ReadAllText(control));
        Game.Audit(n);
    }
}
