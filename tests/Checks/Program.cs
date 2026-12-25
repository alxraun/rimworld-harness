// parents: @.frostline/graph/p-rwh.xml, @.frostline/graph/s-supervisor.xml, @.frostline/graph/s-sandbox.xml, @.frostline/graph/s-protocol.xml
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace Checks;

public sealed record ScenarioResult(string Name, string Requires, string Status, int Checks, string[] Failures, string? Error, string? Blocked, long DurationMs, string[] Output)
{
    public JsonObject ToJson(string[]? statements = null) => new()
    {
        ["name"] = Name, ["requires"] = Requires, ["status"] = Status, ["checks"] = Checks,
        ["failures"] = new JsonArray(Failures.Select(f => (JsonNode)f).ToArray()), ["error"] = Error, ["blocked"] = Blocked,
        ["durationMs"] = DurationMs,
        ["statements"] = statements == null ? null : new JsonArray(statements.Select(s => (JsonNode)s).ToArray())
    };
}

// The suite. The parent orchestrates; every scenario runs in a child process so a crash
// or hang cannot take the suite down. The oracle is the Frostline graph: each scenario
// header cites the statements it verifies. See tests/README.md.
public static class Program
{
    // Evidence policy. A passing scenario leaves nothing behind (its lines are in the
    // console and results.json); any other outcome keeps logs, screenshots and the
    // project minus the copied installs. Sessions are disposable: only the newest
    // KeepSessions created by the runner are kept.
    const int DefaultKeepSessions = 5;
    static readonly TimeSpan RotationGrace = TimeSpan.FromMinutes(15);
    static readonly object ConsoleGate = new();
    static string Root = "";

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args.Length >= 5 && args[2] == "__scenario")
            return await Child(args[0], args[1], args[3], args[4], args.Length > 5 ? args[5] : null);
        return await Parent(args);
    }

    static void Usage()
    {
        Console.WriteLine("""
            Checks <rwh-binary> <stand-in-binary> [selection...] [--game-path DIR] [--session DIR] [--keep] [--keep-sessions N] [--jobs N] [--list]

            selection: scenario name, name prefix (run/), a requirement (cli, sandbox, game, network) or all.
                       A requirement selects every scenario whose most demanding requirement it is.
                       Default: cli sandbox.
                       cli      the rwh binary only
                       sandbox  the product sandbox and the stand-in process (includes cli)
                       game     a licensed RimWorld (needs --game-path), always -Headless (includes sandbox)
                       network  GitHub Releases and SteamCMD with their authorization
            --game-path DIR        installation for scenarios that require game
            --session DIR          reuse DIR; default .work/checks/<timestamp>/
            --keep                 retain everything, including passing scenarios and copied installs
            --keep-sessions N      keep the N newest sessions in .work/checks (default 5, 0 keeps all)
            --jobs N               run up to N scenarios at once (default: processor count / 4, at most 4; 1 is one after another).
                                   A scenario with a `serial:` header always runs alone, after the others.
            --list                 inventory with requirements and verified statements
            Exit codes: 0 all selected scenarios passed, 1 any failure or skip, 3 only blocked scenarios remain, 2 usage or inventory error.
            """);
    }

    // ------------------------------------------------------------------ parent
    static async Task<int> Parent(string[] args)
    {
        Root = Directory.GetCurrentDirectory();
        if (args.Length < 2 || args.Contains("--help") || args.Contains("-h")) { Usage(); return args.Length < 2 ? 2 : 0; }
        string binary = Path.GetFullPath(args[0]), standIn = Path.GetFullPath(args[1]);
        string? game = null, session = null;
        string? sessionParent = null, sessionPrefix = null;
        bool keep = false, list = false;
        int keepSessions = DefaultKeepSessions;
        int jobs = -1;
        var selection = new List<string>();
        for (int i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--game-path": game = Path.GetFullPath(args[++i]); break;
                case "--session": session = Path.GetFullPath(args[++i]); break;
                case "--keep": keep = true; break;
                case "--list": list = true; break;
                case "--jobs":
                    if (i + 1 >= args.Length || !int.TryParse(args[i + 1], out jobs) || jobs < 1 || jobs > 64) { Console.WriteLine("--jobs needs a number from 1 to 64"); return 2; }
                    i++;
                    break;
                case "--keep-sessions":
                    if (i + 1 >= args.Length || !int.TryParse(args[i + 1], out keepSessions) || keepSessions < 0) { Console.WriteLine("--keep-sessions needs a non-negative number"); return 2; }
                    i++;
                    break;
                default: selection.Add(args[i]); break;
            }
        }
        if (game != null && !Directory.Exists(game)) { Console.WriteLine($"game path not found: {game}"); return 2; }
        if (!File.Exists(binary)) { Console.WriteLine($"rwh binary not found: {binary}"); return 2; }
        if (!File.Exists(standIn)) { Console.WriteLine($"stand-in binary not found: {standIn}"); return 2; }
        string? repository = Inventory.RepositoryRoot(Root);
        if (repository == null) { Console.WriteLine($"no .frostline/graph found above {Root}"); return 2; }

        List<Scenario> all;
        try { all = Inventory.Load(Sources()); }
        catch (InvalidDataException e) { Console.WriteLine("inventory error: " + e.Message); return 2; }
        var known = Inventory.Statements(repository);
        var unknownStatements = all.SelectMany(s => s.Verifies.Select(v => (s.Name, Id: v))).Where(x => !known.Contains(x.Id)).ToArray();
        if (unknownStatements.Length > 0)
        {
            Console.WriteLine("scenarios cite statements that are not in .frostline/graph:");
            foreach (var (name, id) in unknownStatements) Console.WriteLine($"  {name}: {id}");
            return 2;
        }

        bool Has(Scenario s, string requirement) => s.Requires.Contains(requirement);
        bool Available(Scenario s) => !Has(s, "game") || game != null;
        // A requirement selects every scenario whose most demanding requirement it is:
        // cli = the binary only, sandbox = stand-in runs, game = the real game, network = external services.
        int Rank(string r) => Array.IndexOf(Inventory.Requirements, r);
        bool Matches(Scenario s, string sel) =>
            sel.Equals("all", StringComparison.OrdinalIgnoreCase) ||
            sel.Equals(s.Name, StringComparison.OrdinalIgnoreCase) ||
            s.Name.StartsWith(sel.EndsWith('/') ? sel : sel + "/", StringComparison.OrdinalIgnoreCase) ||
            (sel.Equals("serial", StringComparison.OrdinalIgnoreCase) && s.Serial) ||
            s.Requires.Contains(sel, StringComparer.OrdinalIgnoreCase) && s.Requires.All(r => Rank(r) <= Rank(sel));

        if (list)
        {
            var shown = selection.Count == 0 ? all : all.Where(s => selection.Any(sel => Matches(s, sel))).ToList();
            foreach (var s in shown)
            {
                Console.WriteLine($"{s.Stand,-16} {s.Name,-28} {(Available(s) ? "" : "(unavailable: --game-path) ")}{(s.Serial ? "(serial) " : "")}{s.Summary}");
                Console.WriteLine($"{"",47}verifies: {string.Join(", ", s.Verifies)}");
            }
            Console.WriteLine($"{shown.Count} scenarios ({all.Count} total); {known.Count} statements in the graph; {all.SelectMany(s => s.Verifies).Distinct().Count(id => known.Contains(id))} cited by at least one scenario");
            return 0;
        }

        if (selection.Count == 0) selection.AddRange(["cli", "sandbox"]);
        var chosen = all.Where(s => selection.Any(sel => Matches(s, sel))).ToArray();
        var unknown = selection.Where(sel => !all.Any(s => Matches(s, sel))).ToArray();
        if (unknown.Length > 0) { Console.WriteLine("No scenario matches: " + string.Join(", ", unknown)); Usage(); return 2; }

        session ??= SessionDirectory(Root, out sessionParent, out sessionPrefix);
        Directory.CreateDirectory(session);
        string version = Version(binary);
        Console.WriteLine($"Checks session {session}");
        Console.WriteLine($"rwh {binary} ({version})");
        Console.WriteLine($"stand-in {standIn}");
        Console.WriteLine($"game {game ?? "(none)"} (-Headless)");
        Console.WriteLine($"OS {Environment.OSVersion} {RuntimeInformation.OSArchitecture}, {RuntimeInformation.FrameworkDescription}");
        Console.WriteLine($"scenarios: {chosen.Length} ({string.Join(", ", chosen.Select(s => s.Name))})");
        if (jobs < 0) jobs = DefaultJobs;
        if (jobs > chosen.Length) jobs = chosen.Length;
        Console.WriteLine($"jobs: {jobs}{(jobs > 1 && chosen.Any(s => s.Serial) ? $" ({chosen.Count(s => s.Serial)} serial scenarios run alone afterwards)" : "")}");
        Console.WriteLine($"evidence: {(keep ? "everything retained (--keep)" : $"kept for non-passing scenarios; newest {keepSessions} sessions")}");

        // Every scenario is a child process in its own directory with its own environment, so
        // scenarios without timing windows share the machine; serial ones run alone afterwards.
        var results = new ScenarioResult[chosen.Length];
        async Task Execute(int i)
        {
            var scenario = chosen[i];
            string dir = Path.Combine(session, scenario.Name.Replace('/', '_'));
            Directory.CreateDirectory(dir);
            ScenarioResult result;
            try
            {
                // A requirement the machine cannot meet is blocked, never passed or skipped silently.
                result = !Available(scenario)
                    ? new ScenarioResult(scenario.Name, scenario.Stand, "blocked", 0, [],
                        "requires game: pass --game-path DIR with a licensed RimWorld installation", "no game installation on this host (--game-path DIR)", 0, [])
                    : await RunChild(binary, standIn, scenario, dir, game);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { result = new ScenarioResult(scenario.Name, scenario.Stand, "failed", 0, [], e.ToString(), null, 0, []); }
            results[i] = result;
            File.WriteAllText(Path.Combine(dir, "output.log"), string.Join('\n', result.Output));
            File.WriteAllText(Path.Combine(dir, "scenario.json"), result.ToJson().ToJsonString());
            lock (ConsoleGate)
            {
                Console.WriteLine();
                Console.WriteLine($"==== {scenario.Name} [{scenario.Stand}] — {scenario.Summary}");
                Console.WriteLine(string.Join('\n', result.Output));
                Console.WriteLine($"==== {scenario.Name}: {result.Status.ToUpperInvariant()} checks={result.Checks} in {result.DurationMs} ms" +
                    (result.Error == null ? "" : $"\n     {result.Error}"));
            }
            // Stands are disposable: keep the logs, screenshots and reports, drop the
            // copied game/stand-in installs so a session does not grow to gigabytes.
            if (!keep) Retain(dir, result.Status);
        }
        async Task Lanes(IEnumerable<int> order)
        {
            // A real game takes a core and about 2 GB: it holds two lanes.
            int Weight(Scenario s) => s.Requires.Contains("game") ? 2 : 1;
            using var free = new SemaphoreSlim(jobs * 2);
            var running = new List<Task>();
            foreach (int i in order)
            {
                int weight = Weight(chosen[i]);
                await free.WaitAsync(weight);
                running.Add(Task.Run(async () => { try { await Execute(i); } finally { free.Release(weight); } }));
            }
            await Task.WhenAll(running);
        }
        var indexes = Enumerable.Range(0, chosen.Length).ToArray();
        if (jobs == 1) foreach (int i in indexes) await Execute(i);
        else
        {
            await Lanes(indexes.Where(i => !chosen[i].Serial));
            foreach (int i in indexes.Where(i => chosen[i].Serial)) await Execute(i);
        }
        var ordered = results.ToList();

        var summary = new JsonObject
        {
            ["session"] = session, ["rwh"] = binary, ["rwhVersion"] = version, ["standIn"] = standIn, ["game"] = game,
            ["os"] = Environment.OSVersion.ToString(), ["runtime"] = RuntimeInformation.FrameworkDescription,
            ["startedAt"] = DateTimeOffset.UtcNow.ToString("O"),
            ["results"] = new JsonArray(ordered.Select((r, i) => r.ToJson(chosen[i].Verifies)).ToArray())
        };
        File.WriteAllText(Path.Combine(session, "results.json"), summary.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(session, "summary.md"), Summary(ordered, session, binary, version, game));
        // Only sessions the runner created by timestamp are rotated, never a --session
        // directory; a session still being written (another run in parallel) is spared.
        if (!keep && keepSessions > 0 && sessionParent != null) Rotate(sessionParent, sessionPrefix!, session, keepSessions);

        Console.WriteLine();
        Console.WriteLine(Summary(ordered, session, binary, version, game));
        bool anyFailure = ordered.Any(r => r.Status is "failed" or "timeout" or "skipped" or "not-implemented");
        bool anyBlocked = ordered.Any(r => r.Status == "blocked");
        int code = anyFailure ? 1 : anyBlocked ? 3 : 0;
        Console.WriteLine($"Checks exit {code}" + (anyBlocked && code == 3 ? " (scenarios blocked on this host: see blocked)" : ""));
        return code;
    }

    // Scenarios wait on processes far more than they compute, so a few lanes fit on one core.
    static int DefaultJobs => Math.Clamp(Environment.ProcessorCount / 4, 1, 4);

    static IEnumerable<(string File, string Text)> Sources()
    {
        var assembly = Assembly.GetEntryAssembly()!;
        foreach (string name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Source/", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            yield return (name["Source/".Length..], reader.ReadToEnd());
        }
    }

    static void Prune(string dir)
    {
        foreach (string rel in new[] { "install", "project/.rwh/game", "project/.rwh/state/Runtime" })
        {
            string path = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
            try { if (Directory.Exists(path)) Directory.Delete(path, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    // A passing scenario is ephemeral; any other outcome keeps its evidence pruned
    // to what the stand cannot reproduce: logs, screenshots, state and reports.
    static void Retain(string dir, string status)
    {
        if (status == "passed")
        {
            try { Directory.Delete(dir, true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Prune(dir);
    }

    // .work/ is disposable scratch (safe to delete at any time); the system temp is
    // the fallback when the tree is not writable.
    static string SessionDirectory(string root, out string? parent, out string? prefix)
    {
        parent = null; prefix = null;
        try
        {
            string dir = Path.Combine(root, ".work", "checks", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(dir);
            // Closed before deletion: Windows refuses to remove a file that is still open.
            using (var probe = new FileStream(Path.Combine(dir, ".write-probe"), FileMode.Create, FileAccess.Write, FileShare.None)) { }
            File.Delete(Path.Combine(dir, ".write-probe"));
            parent = Path.GetDirectoryName(dir); prefix = "";
            return dir;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            prefix = "rwh-checks-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string dir = Path.Combine(Path.GetTempPath(), prefix);
            Directory.CreateDirectory(dir);
            parent = Path.GetTempPath(); prefix = "rwh-checks-";
            return dir;
        }
    }

    // Deletes every timestamped session except the newest keep; a directory whose
    // root changed recently may belong to a run still in progress and is spared.
    static void Rotate(string parent, string prefix, string current, int keep)
    {
        var sessions = Directory.GetDirectories(parent, prefix + "*")
            .Where(d => Path.GetFileName(d)[prefix.Length..] is string stamp && stamp.Length == 15 && stamp.All(c => char.IsAsciiDigit(c) || c == '-'))
            .OrderBy(d => Path.GetFileName(d), StringComparer.Ordinal)
            .ToList();
        foreach (string old in sessions.SkipLast(keep))
        {
            if (old == current || DateTime.UtcNow - Directory.GetLastWriteTimeUtc(old) < RotationGrace) continue;
            try { Directory.Delete(old, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"could not remove old session {old}: {e.Message}"); }
        }
    }

    // The product version as rwh --version reports it (commit included); the native
    // apphost carries no version resource, so FileVersionInfo is only a fallback.
    static string Version(string binary)
    {
        try
        {
            var start = new ProcessStartInfo(binary) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("--version");
            using var process = Process.Start(start);
            string? line = process?.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)).Result;
            process?.WaitForExit(10_000);
            if (process?.ExitCode == 0 && !string.IsNullOrWhiteSpace(line)) return line.Trim();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or System.TimeoutException or AggregateException) { }
        var info = FileVersionInfo.GetVersionInfo(binary);
        return info.ProductVersion is { Length: > 0 } v ? v : "unknown";
    }

    static async Task<ScenarioResult> RunChild(string binary, string standIn, Scenario scenario, string dir, string? game)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Root };
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) is "dotnet" or "dotnet.exe")
            start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
        start.ArgumentList.Add(binary); start.ArgumentList.Add(standIn); start.ArgumentList.Add("__scenario");
        start.ArgumentList.Add(scenario.Name); start.ArgumentList.Add(dir);
        if (game != null) start.ArgumentList.Add(game);
        start.Environment["CHECKS_ROOT"] = Root;
        var sw = Stopwatch.StartNew();
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await Task.WhenAny(process.WaitForExitAsync(), Task.Delay(scenario.TimeoutMs));
        string status = process.HasExited ? "exited" : "timeout";
        if (!process.HasExited)
        {
            try { process.Kill(true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync();
        }
        // A surviving descendant may still hold the child's stdout pipe (Windows handle inheritance);
        // never let that block the whole suite after a scenario timeout.
        string text = await Task.WhenAny(stdout, Task.Delay(5000)) == stdout ? await stdout : "";
        string err = await Task.WhenAny(stderr, Task.Delay(2000)) == stderr ? await stderr : "";
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        JsonObject? json = null;
        string? last = lines.LastOrDefault(l => l.StartsWith("Checks-Result ", StringComparison.Ordinal));
        if (last != null)
        {
            try { json = JsonNode.Parse(last["Checks-Result ".Length..])?.AsObject(); } catch (System.Text.Json.JsonException) { }
            lines.Remove(last);
        }
        if (json != null)
            return new ScenarioResult(scenario.Name, scenario.Stand, (string)json["status"]!, json["checks"]?.GetValue<int>() ?? 0,
                json["failures"]?.AsArray().Select(f => (string?)f ?? "").ToArray() ?? [], json["error"]?.GetValue<string>(),
                json["blocked"]?.GetValue<string>(), sw.ElapsedMilliseconds, lines.ToArray());
        // No result line: the scenario crashed or hung. Report the raw output honestly.
        if (err.Length > 0) lines.Add("stderr: " + err.TrimEnd());
        return new ScenarioResult(scenario.Name, scenario.Stand, status == "timeout" ? "timeout" : "failed", 0, [],
            status == "timeout" ? $"scenario exceeded {scenario.TimeoutMs} ms and was killed (exit {process.ExitCode})" : $"scenario process exited with {process.ExitCode} without Checks-Result",
            null, sw.ElapsedMilliseconds, lines.ToArray());
    }

    static string Summary(List<ScenarioResult> results, string session, string binary, string version, string? game)
    {
        var text = new StringBuilder();
        text.AppendLine("# Checks summary");
        text.AppendLine($"- session: {session}");
        text.AppendLine($"- rwh: {binary} ({version})");
        text.AppendLine($"- game path: {game ?? "(none)"}");
        text.AppendLine($"- OS: {Environment.OSVersion}, {RuntimeInformation.FrameworkDescription}");
        text.AppendLine();
        text.AppendLine("| scenario | requires | status | checks | ms | note |");
        text.AppendLine("|---|---|---|---|---|---|");
        foreach (var r in results)
            text.AppendLine($"| {r.Name} | {r.Requires} | {r.Status} | {r.Checks} | {r.DurationMs} | {(r.Error ?? r.Blocked ?? "").Replace("|", "\\|")} |");
        text.AppendLine();
        foreach (string requirement in Inventory.Requirements)
        {
            var group = results.Where(r => r.Requires.Contains(requirement)).ToArray();
            if (group.Length == 0) continue;
            text.AppendLine($"- {requirement}: {group.Count(r => r.Status == "passed")} passed, {group.Count(r => r.Status == "failed")} failed, {group.Count(r => r.Status == "timeout")} timeout, {group.Count(r => r.Status == "blocked")} blocked, {group.Count(r => r.Status == "skipped")} skipped, {group.Count(r => r.Status == "not-implemented")} not implemented");
        }
        var evidence = results.Where(r => r.Status != "passed").ToList();
        if (evidence.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("Evidence kept for every non-passing scenario:");
            foreach (var r in evidence) text.AppendLine($"- {r.Name} ({r.Status}): {Path.Combine(session, r.Name.Replace('/', '_'))}");
        }
        return text.ToString();
    }

    // ------------------------------------------------------------------ child
    sealed class Tee(TextWriter inner) : TextWriter
    {
        public override Encoding Encoding => inner.Encoding;
        public override void Write(char value) => inner.Write(value);
        public override void Write(string? value) => inner.Write(value);
        public override void WriteLine(string? value)
        {
            if (value != null && value.StartsWith("SKIP ", StringComparison.Ordinal)) Cli.Skipped = true;
            inner.WriteLine(value);
        }
        public override void WriteLine() => inner.WriteLine();
    }

    static async Task<int> Child(string binary, string standIn, string name, string dir, string? game)
    {
        string root = Environment.GetEnvironmentVariable("CHECKS_ROOT") ?? Directory.GetCurrentDirectory();
        var scenario = Inventory.Load(Sources()).FirstOrDefault(s => s.Name == name) ?? throw new ArgumentException($"Unknown scenario {name}");
        string project = Path.Combine(dir, "project"), install = Path.Combine(dir, "install");
        Cli.Configure(root, binary, project, install, dir);
        Cli.GamePath = game;
        Directory.SetCurrentDirectory(project);
        Console.SetOut(new Tee(Console.Out));
        Console.WriteLine($"scenario {name} [{scenario.Stand}]: {scenario.Summary}");
        var sw = Stopwatch.StartNew();
        string status; string? error = null;
        Cli.Reset();
        try
        {
            // Every stand except the game is built from the stand-in process; the game
            // stand is initialized by the scenario itself from --game-path.
            if (!scenario.Requires.Contains("game")) Install.Build(standIn, install);
            await (Task)scenario.Method.Invoke(null, null)!;
            status = Cli.Failures.Count > 0 ? "failed" : Cli.Skipped ? "skipped" : "passed";
            if (status == "passed" && Cli.Checks == 0) { status = "failed"; error = "scenario recorded no checks"; }
        }
        catch (CheckException e) { status = "failed"; error = e.Message; }
        catch (BlockedException e) { status = "blocked"; error = e.Message; }
        catch (NotImplementedException e) { status = "not-implemented"; error = e.Message; }
        catch (NotSupportedException e) { status = "skipped"; error = e.Message; }
        catch (Exception e) { status = "failed"; error = e.ToString(); Console.WriteLine("  EXCEPTION " + e); }
        finally
        {
            await Cli.Cleanup();
        }
        var result = new JsonObject
        {
            ["name"] = name, ["status"] = status, ["checks"] = Cli.Checks,
            ["failures"] = new JsonArray(Cli.Failures.Select(f => (JsonNode)f).ToArray()),
            ["error"] = error, ["blocked"] = status == "blocked" ? Cli.Blocked ?? error : null,
            ["durationMs"] = sw.ElapsedMilliseconds
        };
        Console.Out.Flush();
        await Console.Out.WriteLineAsync("Checks-Result " + result.ToJsonString());
        await Console.Out.FlushAsync();
        return 0;
    }
}
