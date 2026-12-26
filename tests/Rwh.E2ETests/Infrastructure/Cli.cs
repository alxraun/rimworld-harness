// parents: @.frostline/graph/p-rwh.xml, @.frostline/graph/m-commands.xml, @.frostline/graph/m-output.xml
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Rwh.E2ETests;

// One invocation of the product binary. Stdout is kept verbatim so a failing
// assertion can show what the CLI actually printed.
public sealed record CallResult(int Code, string Stdout, string Stderr, JsonObject? Json, string Command, string Cwd)
{
    public override string ToString() => $"rwh {Command} -> exit {Code}\nstdout: {Stdout}\nstderr: {Stderr}";
}

sealed class CheckException(string message) : Exception(message);
sealed class BlockedException(string reason) : Exception(reason);
sealed class MultipleException(string message) : Exception(message);

// Drives the product only through its public CLI and files on disk.
public static class Cli
{
    public static string Root = "", Binary = "", Project = "", Install = "", ScenarioDir = "";
    public static string? GamePath;
    public static CallResult? Last { get; private set; }
    public static readonly List<CallResult> Calls = [];
    public static readonly List<string> Failures = [];
    public static string? Blocked;
    public static bool Skipped { get; set; }
    public static int Checks { get; private set; }
    static readonly List<string> Log = [];
    static int soft;
    static readonly List<string> SoftFailures = [];

    public static void Configure(string root, string binary, string project, string install, string scenarioDir)
    {
        Root = root; Binary = binary; Project = project; Install = install; ScenarioDir = scenarioDir;
        Directory.CreateDirectory(project);
    }

    // Only fixed labels leave the child. Never put script text or credentials in timing data.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> timings = new();
    public static JsonObject CommandTimings() => new(timings.Select(pair =>
        KeyValuePair.Create<string, JsonNode?>(pair.Key, JsonValue.Create(pair.Value))));

    public static void Reset()
    {
        timings.Clear(); Calls.Clear(); Failures.Clear(); Log.Clear(); Blocked = null; Skipped = false; Checks = 0; Last = null; soft = 0; SoftFailures.Clear();
    }

    public static IReadOnlyList<string> Output => Log;

    static void Line(string text)
    {
        Log.Add(text);
        Console.WriteLine(text);
    }

    // One observation. A failure records expected and actual values and stops the scenario,
    // as an assertion does in any test runner: later checks would depend on this one.
    public static void Check(bool ok, string description, object? expected = null, object? actual = null)
    {
        Checks++;
        if (ok) { Line($"  ok   {description}"); return; }
        string text = $"  FAIL {description}" + (expected == null ? "" : $"\n       expected: {expected}") +
                      (actual == null ? "" : $"\n       actual:   {actual}");
        Failures.Add(text);
        Line(text);
        if (soft == 0) throw new CheckException(text);
        SoftFailures.Add(text);
    }

    // The message of a SANDBOX_UNAVAILABLE result, parsed from stdout when the caller built
    // the CallResult directly (background runs carry Json == null).
    internal static string? SandboxUnavailable(CallResult r)
    {
        var json = r.Json;
        if (json == null && r.Stdout.Trim().Length > 0)
        {
            try { json = JsonNode.Parse(r.Stdout.Trim()) as JsonObject; }
            catch (System.Text.Json.JsonException) { return null; }
        }
        return (string?)json?["error"] == "SANDBOX_UNAVAILABLE" ? (string?)json?["message"] ?? "SANDBOX_UNAVAILABLE" : null;
    }

    // Independent checks: every one is recorded even after a failure; the scenario
    // stops at the end of the block if any of them failed.
    public static async Task Multiple(Func<Task> checks)
    {
        if (soft > 0) throw new InvalidOperationException("Multiple cannot nest");
        soft = 1;
        try { await checks(); }
        finally { soft = 0; }
        if (SoftFailures.Count > 0)
        {
            string text = string.Join("\n", SoftFailures);
            SoftFailures.Clear();
            throw new MultipleException(text);
        }
    }

    public static void Equal(object? expected, object? actual, string description) =>
        Check(string.Equals(expected?.ToString(), actual?.ToString() ?? "null", StringComparison.Ordinal), description, expected, actual?.ToString() ?? "null");

    public static void Note(string text) => Line($"  note {text}");
    public static void Skip(string reason) { Skipped = true; Line($"  SKIP {reason}"); }

    static string Describe(string description, JsonObject json) => description + $"  [{json.ToJsonString()}]";

    // Runs the binary. --json is inserted before any -- separator so game arguments stay intact.
    public static async Task<CallResult> Raw(bool json, string? stdin, string? cwd, params string[] args)
    {
        var start = new ProcessStartInfo(Binary) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = cwd ?? Project };
        string[] head = args.TakeWhile(a => a != "--").ToArray(), tail = args.SkipWhile(a => a != "--").ToArray();
        string[] actual = json ? (head.Contains("--json") ? [.. head, .. tail] : [.. head, "--json", .. tail]) : args;
        foreach (string a in actual) start.ArgumentList.Add(a);
        var sw = Stopwatch.StartNew();
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (stdin != null) { await process.StandardInput.WriteAsync(stdin); }
        process.StandardInput.Close();
        await process.WaitForExitAsync();
        string label = head.FirstOrDefault(a => a is "run" or "stop" or "init" or "exec" or "status") ?? "other";
        long elapsed = sw.ElapsedMilliseconds;
        timings.AddOrUpdate(label, elapsed, (_, total) => total + elapsed);
        var result = new CallResult(process.ExitCode, await stdout, await stderr, null, string.Join(" ", args), start.WorkingDirectory);
        JsonObject? parsed = null;
        if (json)
        {
            string text = result.Stdout.Trim();
            try { parsed = text.Length > 0 ? JsonNode.Parse(text) as JsonObject : null; }
            catch (System.Text.Json.JsonException) { parsed = null; }
            Check(parsed != null, $"rwh {result.Command}: stdout is exactly one JSON object", "JSON object", result.Stdout.Length > 600 ? result.Stdout[..600] + "…" : result.Stdout);
            bool verbose = head.Contains("--verbose") || head.Contains("-v");
            Check(verbose || result.Stderr.Length == 0, $"rwh {result.Command}: JSON mode keeps stderr for --verbose progress only", "empty stderr unless --verbose", Truncate(result.Stderr));
            result = result with { Json = parsed };
        }
        Last = result;
        Calls.Add(result);
        return result;
    }

    // Runs the binary with a real terminal on stdin (Linux `script` allocates a pty), so
    // Console.IsInputRedirected is false. Used by the "exec without CODE/--file" contract.
    // Windows has no `script`; there an inherited console is enough when the runner has one.
    public static async Task<CallResult> Tty(string cwd, params string[] args)
    {
        string? script = OperatingSystem.IsLinux() ? "/usr/bin/script" : null;
        if (script != null && File.Exists(script))
        {
            static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";
            var start = new ProcessStartInfo(script)
            {
                UseShellExecute = false, RedirectStandardInput = false, RedirectStandardOutput = true,
                RedirectStandardError = true, WorkingDirectory = cwd
            };
            // `script` gives a real pty, so without TERM=dumb the .NET terminal feature
            // detection kicks in and emits control sequences into the captured streams.
            start.Environment["TERM"] = "dumb";
            start.ArgumentList.Add("-q"); start.ArgumentList.Add("-e");
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(Quote(Binary) + " " + string.Join(" ", args.Select(Quote)));
            start.ArgumentList.Add("/dev/null");
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return Record(process.ExitCode, (await stdout).Replace("\r\n", "\n"), await stderr, cwd, args);
        }
        if (!Console.IsInputRedirected)
        {
            var start = new ProcessStartInfo(Binary)
            {
                UseShellExecute = false, RedirectStandardInput = false, RedirectStandardOutput = true,
                RedirectStandardError = true, WorkingDirectory = cwd
            };
            foreach (string arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return Record(process.ExitCode, await stdout, await stderr, cwd, args);
        }
        throw new NotSupportedException("the runner has no terminal stdin");
    }

    static CallResult Record(int code, string stdout, string stderr, string cwd, string[] args)
    {
        var result = new CallResult(code, stdout, stderr, null, string.Join(" ", args), cwd);
        JsonObject? parsed = null;
        string text = result.Stdout.Trim();
        try { parsed = text.Length > 0 ? JsonNode.Parse(text) as JsonObject : null; }
        catch (System.Text.Json.JsonException) { parsed = null; }
        result = result with { Json = parsed };
        Last = result; Calls.Add(result);
        return result;
    }

    public static string Truncate(string text, int max = 600) => text.Length <= max ? text : text[..max] + "…";

    // Successful call: exit 0 and no error field.
    public static async Task<JsonObject> Call(params string[] args) => await Call(null, null, args);

    public static async Task<JsonObject> CallIn(string cwd, params string[] args) => await Call(cwd, null, args);

    public static async Task<JsonObject> CallStdin(string stdin, params string[] args) => await Call(null, stdin, args);

    static async Task<JsonObject> Call(string? cwd, string? stdin, string[] args)
    {
        var result = await Raw(true, stdin, cwd, args);
        string? error = (string?)result.Json?["error"];
        // Before Check: a sandbox-less host must block the scenario, not record a failure.
        if (error == "SANDBOX_UNAVAILABLE") { Blocked = result.Json?["message"]?.ToString() ?? "SANDBOX_UNAVAILABLE"; throw new BlockedException(Blocked); }
        Check(result.Code == 0 && error == null, $"rwh {result.Command} succeeds", "exit 0 without error", result);
        if (Blocked != null) throw new BlockedException(Blocked);
        return result.Json!;
    }

    // Expected refusal: the given stable code and its exit code (07.28: 2 for INVALID_ARGUMENT, 130 INTERRUPTED, otherwise 1).
    public static Task<JsonObject> Fail(string code, params string[] args) => Fail(code, null, null, args);

    public static Task<JsonObject> FailIn(string cwd, string code, params string[] args) => Fail(code, null, cwd, args);

    public static Task<JsonObject> FailStdin(string stdin, string code, params string[] args) => Fail(code, stdin, null, args);

    public static async Task<JsonObject> Fail(string code, string? stdin, string? cwd, string[] args)
    {
        int exit = code == "INVALID_ARGUMENT" ? 2 : code == "INTERRUPTED" ? 130 : 1;
        var result = await Raw(true, stdin, cwd, args);
        string? actual = (string?)result.Json?["error"];
        // Before Check: a sandbox-less host must block the scenario, not record a failure.
        if (actual == "SANDBOX_UNAVAILABLE") { Blocked = result.Json?["message"]?.ToString() ?? "SANDBOX_UNAVAILABLE"; throw new BlockedException(Blocked); }
        bool ok = actual == code && result.Code == exit;
        Check(ok, $"rwh {result.Command} is refused with {code}", $"{code}, exit {exit}", result);
        if (!ok) throw new CheckException($"rwh {result.Command}: expected {code}");
        return result.Json!;
    }

    // Non-JSON mode for checks of the human output and exit codes.
    public static Task<CallResult> Plain(params string[] args) => Raw(false, "", null, args);

    public static Task<CallResult> PlainStdin(string stdin, params string[] args) => Raw(false, stdin, null, args);

    // A call that must keep running: the process is returned together with its eventual result.
    public static Task<Background> Background(params string[] args) => BackgroundIn(null, args);

    public static async Task<Background> BackgroundIn(string? cwd, string[] args)
    {
        var start = new ProcessStartInfo(Binary) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = cwd ?? Project };
        string[] actual = args.TakeWhile(a => a != "--").Append("--json").Concat(args.SkipWhile(a => a != "--")).ToArray();
        foreach (string a in actual) start.ArgumentList.Add(a);
        var process = Process.Start(start)!;
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        var done = new TaskCompletionSource<Task<CallResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            try
            {
                await process.WaitForExitAsync();
                var inner = Task.FromResult(new CallResult(process.ExitCode, await stdout, await stderr, null, string.Join(" ", args), start.WorkingDirectory));
                // A refused background run (no sandbox mechanism) must mark the scenario blocked
                // before file-polling wait helpers fail on the snapshot that will never appear.
                string? sandbox = SandboxUnavailable(await inner);
                if (sandbox != null && Blocked == null) Blocked = sandbox;
                done.TrySetResult(inner);
            }
            catch (Exception e) { done.TrySetException(e); }
        });
        return new Background(process, done.Task);
    }

    // CLI run whose stdin stays open so Ctrl+C can be delivered while it waits.
    public static Process Interruptible(string cwd, params string[] args)
    {
        var start = new ProcessStartInfo(Binary) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = cwd };
        foreach (string a in args) start.ArgumentList.Add(a);
        var process = Process.Start(start)!;
        return process;
    }

    public static Task<JsonObject> InitStand() => Call("init", "--game-path", Install);

    // Best effort cleanup so a failed scenario leaves no game or supervisor behind.
    public static async Task Cleanup()
    {
        string state = Path.Combine(Project, ".rwh", "state", "run.json");
        JsonObject? Snapshot() => File.Exists(state) ? JsonNode.Parse(File.ReadAllText(state)) as JsonObject : null;
        bool Busy(JsonObject? run) => run?["state"]?.GetValue<string>() is { } phase && phase is not ("finished" or "failed");
        try
        {
            if (Busy(Snapshot()))
            {
                Line("  cleanup: stand busy, requesting stop");
                // The stop limit is the product's own; this bound only keeps a wedged CLI from hanging the suite.
                var stop = Raw(true, "", null, "stop");
                if (await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(90))) != stop) Line("  cleanup: stop did not answer within 90 s");
            }
        }
        catch (Exception e) { Line($"  cleanup: {e.GetType().Name}: {e.Message}"); }
        try
        {
            var run = Snapshot();
            if (Busy(run))
            {
                // Refusal to stop or a dead supervisor: terminate by the pids it recorded.
                if (run?["owner"]?.GetValue<int>() is { } owner && owner > 0) Kill(owner);
                if (run?["game"]?["pid"]?.GetValue<int>() is { } game && game > 0) Kill(game);
            }
        }
        catch (Exception e) { Line($"  cleanup: {e.GetType().Name}: {e.Message}"); }
    }

    // Delivers a POSIX signal to a process (Unix only).
    public static void Signal(int pid, string signal)
    {
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true };
        start.ArgumentList.Add("-c"); start.ArgumentList.Add($"kill -{signal} {pid}");
        using var sh = Process.Start(start)!;
        sh.WaitForExit();
    }

    // SIGKILL to exactly one pid (Unix) or Process.Kill (Windows): never the process tree,
    // so a supervisor can be crashed while its game keeps running.
    public static void KillProcessOnly(int pid)
    {
        if (OperatingSystem.IsWindows())
        {
            // Kill(true) would also terminate the game; the product keeps it in a Job Object.
            try { using var p = Process.GetProcessById(pid); p.Kill(); p.WaitForExit(5000); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return;
        }
        Signal(pid, "KILL");
        try { using var p = Process.GetProcessById(pid); p.WaitForExit(5000); } catch (ArgumentException) { }
    }

    public static bool Alive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    public static void Kill(int pid)
    {
        try { using var p = Process.GetProcessById(pid); p.Kill(true); p.WaitForExit(5000); Console.WriteLine($"  cleanup: killed pid {pid}"); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}

public sealed class Background(Process process, Task<Task<CallResult>> done)
{
    public Process Process => process;
    public Task<Task<CallResult>> Done => done;
    public bool Exited => process.HasExited;
    public async Task<CallResult> Result(CancellationToken ct = default)
    {
        var inner = await done.WaitAsync(ct);
        var result = await inner;
        string? sandbox = Cli.SandboxUnavailable(result);
        if (sandbox != null) { Cli.Blocked = sandbox; throw new BlockedException(sandbox); }
        return result;
    }
    public void Kill()
    {
        try { process.Kill(true); process.WaitForExit(5000); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
