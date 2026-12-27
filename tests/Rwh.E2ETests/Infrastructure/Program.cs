// parents: @.frostline/graph/s-testing.xml, @.frostline/graph/m-test-scheduling.xml, @.frostline/graph/m-test-evidence.xml, @.frostline/graph/m-test-fixtures.xml
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace Rwh.E2ETests;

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
            return await Child(args[0], args[1], args[3], args[4], args.ElementAtOrDefault(5), args.ElementAtOrDefault(6), args.ElementAtOrDefault(7) == "continue");
        return await Parent(args);
    }

    static void Usage()
    {
        Console.WriteLine("""
            Rwh.E2ETests [selection...] [--rwh FILE] [--fake-game FILE] [--game-path DIR] [--session DIR] [--keep] [--keep-sessions N] [--jobs N] [--list]

            selection: quick (smoke tests), affected (local Git changes), scenario name, name prefix (run/), a requirement (cli, sandbox, game, network) or all.
                       A requirement selects every scenario whose most demanding requirement it is.
                       Default: cli sandbox.
                       cli      the rwh binary only
                       sandbox  the product sandbox and the stand-in process (includes cli)
                       game     a licensed RimWorld (needs --game-path), always -Headless (includes sandbox)
                       network  GitHub Releases and SteamCMD with their authorization
            --rwh FILE             use an existing host instead of building from source
            --fake-game FILE       use an existing FakeGame publish directory via its executable
            --game-path DIR        licensed installation for game scenarios (default: RWH_GAME_PATH)
            --session DIR          reuse DIR; default .work/tests/<timestamp>/
            --keep                 retain everything, including passing scenarios and copied installs
            --keep-sessions N      keep the N newest sessions in .work/tests (default 5, 0 keeps all)
            --jobs N               run up to N scenarios at once (default: processor count / 4, at most 4; 1 is one after another).
                                   A scenario with a `serial:` header always runs alone, after the others.
            --list                 inventory with requirements and verified statements
            Exit codes: 0 all selected scenarios passed, 1 any failure or skip, 3 only blocked scenarios remain, 2 usage or inventory error.
            """);
    }

    // ------------------------------------------------------------------ parent
    static async Task<int> Parent(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h")) { Usage(); return 0; }
        string? repository = TestDiscovery.RepositoryRoot(Directory.GetCurrentDirectory())
            ?? TestDiscovery.RepositoryRoot(AppContext.BaseDirectory);
        if (repository == null) { Console.Error.WriteLine("Cannot locate the repository (.frostline/graph)."); return 2; }
        Root = repository;
        string? binary = null, standIn = null, game = null, session = null;
        // Keep the original two-path invocation for existing scripts.
        int first = 0;
        if (args.Length >= 2 && !args[0].StartsWith('-') && !args[1].StartsWith('-') &&
            (File.Exists(args[0]) || Path.IsPathFullyQualified(args[0])))
        {
            binary = Path.GetFullPath(args[0]);
            standIn = Path.GetFullPath(args[1]);
            first = 2;
        }
        string? sessionParent = null, sessionPrefix = null;
        bool keep = false, list = false;
        int keepSessions = DefaultKeepSessions;
        int jobs = -1;
        var selection = new List<string>();
        for (int i = first; i < args.Length; i++)
        {
            if (args[i] is "--rwh" or "--fake-game" or "--game-path" or "--session" &&
                (i + 1 == args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--")))
            {
                Console.Error.WriteLine($"{args[i]} needs a path");
                return 2;
            }
            switch (args[i])
            {
                case "--rwh": binary = Path.GetFullPath(args[++i]); break;
                case "--fake-game": standIn = Path.GetFullPath(args[++i]); break;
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
        if (game == null && Environment.GetEnvironmentVariable("RWH_GAME_PATH") is { Length: > 0 } path &&
            Directory.Exists(path)) game = Path.GetFullPath(path);
        if (game != null && !Directory.Exists(game)) { Console.Error.WriteLine($"game path not found: {game}"); return 2; }

        List<Scenario> all;
        try { all = TestDiscovery.Load(Sources()); }
        catch (InvalidDataException e) { Console.WriteLine("inventory error: " + e.Message); return 2; }
        var known = TestDiscovery.Statements(repository);
        var unknownStatements = all.SelectMany(s => s.Verifies.Select(v => (s.Name, Id: v))).Where(x => !known.Contains(x.Id)).ToArray();
        if (unknownStatements.Length > 0)
        {
            Console.WriteLine("scenarios cite statements that are not in .frostline/graph:");
            foreach (var (name, id) in unknownStatements) Console.WriteLine($"  {name}: {id}");
            return 2;
        }

        if (selection.RemoveAll(x => x.Equals("affected", StringComparison.OrdinalIgnoreCase)) > 0)
            selection.AddRange(AffectedTests.Select(repository, all, game != null));
        if (selection.RemoveAll(x => x.Equals("quick", StringComparison.OrdinalIgnoreCase)) > 0)
            selection.AddRange(["help/root", "init/new-project", "run/lifecycle", "exec/arguments"]);
        bool Has(Scenario s, string requirement) => s.Requires.Contains(requirement);
        bool Available(Scenario s) => !Has(s, "game") || game != null;
        // A requirement selects every scenario whose most demanding requirement it is:
        // cli = the binary only, sandbox = stand-in runs, game = the real game, network = external services.
        int Rank(string r) => Array.IndexOf(TestDiscovery.Requirements, r);
        bool Matches(Scenario s, string sel) =>
            sel.Equals("all", StringComparison.OrdinalIgnoreCase) ||
            sel.Equals(s.Name, StringComparison.OrdinalIgnoreCase) ||
            s.Name.StartsWith(sel.EndsWith('/') ? sel : sel + "/", StringComparison.OrdinalIgnoreCase) ||
            (sel.Equals("serial", StringComparison.OrdinalIgnoreCase) && s.Serial) ||
            s.Requires.Contains(sel, StringComparer.OrdinalIgnoreCase) && s.Requires.All(r => Rank(r) <= Rank(sel));

        var unknown = selection.Where(sel => !all.Any(s => Matches(s, sel))).ToArray();
        if (unknown.Length > 0) { Console.WriteLine("No scenario matches: " + string.Join(", ", unknown)); Usage(); return 2; }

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
        bool needFake = chosen.Any(s => !Has(s, "game"));
        bool needGame = game != null && chosen.Any(s => Has(s, "game"));
        try
        {
            (binary, standIn) = await TestArtifacts.Prepare(repository, binary, standIn, needFake, needGame);
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }

        session ??= SessionDirectory(Root, out sessionParent, out sessionPrefix);
        Directory.CreateDirectory(session);
        string version = binary == null ? "unavailable" : Version(binary);
        Console.WriteLine($"E2E session {session}");
        Console.WriteLine($"rwh {binary} ({version})");
        if (standIn != null) Console.WriteLine($"FakeGame {standIn}");
        Console.WriteLine($"game {game ?? "(none)"} (-Headless)");
        Console.WriteLine($"OS {Environment.OSVersion} {RuntimeInformation.OSArchitecture}, {RuntimeInformation.FrameworkDescription}");
        Console.WriteLine($"scenarios: {chosen.Length} ({string.Join(", ", chosen.Select(s => s.Name))})");
        if (jobs < 0) jobs = DefaultJobs;
        if (jobs > chosen.Length) jobs = chosen.Length;
        Console.WriteLine($"jobs: {jobs}{(jobs > 1 && chosen.Any(s => s.Serial) ? $" ({chosen.Count(s => s.Serial)} serial scenarios run alone afterwards)" : "")}");
        Console.WriteLine($"evidence: {(keep ? "everything retained (--keep)" : $"kept for non-passing scenarios; newest {keepSessions} sessions")}");

        // Results are indexed by discovery order even when fixtures run concurrently.
        var results = new TestResult[chosen.Length];
        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        var wall = Stopwatch.StartNew();
        string DirectoryFor(int i) => Path.Combine(session, chosen[i].Name.Replace('/', '_'));
        async Task Execute(int i, string? shared = null, bool more = false)
        {
            var scenario = chosen[i];
            string dir = DirectoryFor(i);
            Directory.CreateDirectory(dir);
            TestResult result;
            try
            {
                // A requirement the machine cannot meet is blocked, never passed or skipped silently.
                result = !Available(scenario)
                    ? new TestResult(scenario.Name, scenario.Stand, "blocked", 0, [],
                        "requires game: pass --game-path DIR with a licensed RimWorld installation", "no game installation on this host (--game-path DIR)", 0, [])
                    : await RunChild(binary!, standIn ?? "", scenario, dir, game, shared, more);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { result = new TestResult(scenario.Name, scenario.Stand, "failed", 0, [], e.ToString(), null, 0, []); }
            // Only the final user of a shared stand may dispose it. Keep failed
            // stands intact for diagnosis until their session rotates out.
            if (!keep && !more && result.Status == "passed" && OperatingSystem.IsWindows())
            {
                try { await CleanStand(binary!, shared ?? dir); }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    result = result with { Status = "failed", Error = $"Stand cleanup failed: {e.Message}" };
                }
            }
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
            if (!keep && shared == null) Retain(dir, result.Status);
        }
        // Only tests that start a fresh flat map and can return to the menu share
        // a process. Each still runs in a separate child with its own deadline.
        var batch = Enumerable.Range(0, chosen.Length).Where(i => game != null &&
            chosen[i].Name is "lib/pawns" or "lib/things" or "lib/snapshot").ToArray();
        async Task RunGroup(int index)
        {
            if (batch.Length < 2 || !batch.Contains(index)) { await Execute(index); return; }
            if (index != batch[0]) return;
            string? shared = null;
            foreach (int i in batch)
            {
                shared ??= DirectoryFor(i);
                bool more = i != batch[^1];
                await Execute(i, shared, more);
                string status = results[i].Status;
                if (status != "passed" || !more)
                {
                    if (status != "passed")
                        File.WriteAllText(Path.Combine(DirectoryFor(i), "fixture.txt"), shared);
                    if (!keep) Retain(shared, status);
                    shared = null;
                }
                if (!keep && DirectoryFor(i) != shared && status == "passed" && Directory.Exists(DirectoryFor(i)))
                    Retain(DirectoryFor(i), status);
            }
        }
        await TestScheduler.Run(chosen, jobs, RunGroup);
        var ordered = results.ToList();

        var summary = new JsonObject
        {
            ["session"] = session, ["rwh"] = binary, ["rwhVersion"] = version, ["standIn"] = standIn, ["game"] = game,
            ["os"] = Environment.OSVersion.ToString(), ["runtime"] = RuntimeInformation.FrameworkDescription,
            ["startedAt"] = startedAt.ToString("O"), ["durationMs"] = wall.ElapsedMilliseconds, ["jobs"] = jobs,
            ["results"] = new JsonArray(ordered.Select((r, i) => r.ToJson(chosen[i].Verifies)).ToArray())
        };
        File.WriteAllText(Path.Combine(session, "results.json"), summary.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(session, "summary.md"), Summary(ordered, session, binary, version, game));
        // Only sessions the runner created by timestamp are rotated, never a --session
        // directory; a session still being written (another run in parallel) is spared.
        if (!keep && keepSessions > 0 && sessionParent != null) await Rotate(sessionParent, sessionPrefix!, session, keepSessions, binary!);

        Console.WriteLine();
        Console.WriteLine(Summary(ordered, session, binary, version, game));
        bool anyFailure = ordered.Any(r => r.Status is "failed" or "timeout" or "skipped" or "not-implemented");
        bool anyBlocked = ordered.Any(r => r.Status == "blocked");
        int code = anyFailure ? 1 : anyBlocked ? 3 : 0;
        Console.WriteLine($"E2E exit {code}" + (anyBlocked && code == 3 ? " (scenarios blocked on this host: see blocked)" : ""));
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
            string dir = Path.Combine(root, ".work", "tests", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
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

    static async Task CleanStand(string binary, string dir)
    {
        // A profile can only have been created after Run admission. Never let
        // CLI project discovery fall through to a parent of the fixture.
        string project = Path.Combine(dir, "project");
        if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint) || !Directory.Exists(project) ||
            File.GetAttributes(project).HasFlag(FileAttributes.ReparsePoint)) return;
        if (!Directory.Exists(Path.Combine(project, ".rwh", "runs"))) return;
        if (!File.Exists(Path.Combine(project, "rwh.yaml")))
            throw new IOException($"Missing stand manifest in {project}");

        var start = new ProcessStartInfo(binary)
        {
            WorkingDirectory = project, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "clean", "--yes", "--json" }
        };
        using var process = Process.Start(start) ?? throw new IOException("Cannot start rwh clean");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90)); }
        catch (TimeoutException)
        {
            process.Kill();
            throw new IOException($"rwh clean timed out in {project}");
        }
        await Task.WhenAll(output, error);
        if (process.ExitCode != 0)
            throw new IOException($"rwh clean failed in {project}: {await output} {await error}");
    }

    // Deletes every timestamped session except the newest keep; a directory whose
    // root changed recently may belong to a run still in progress and is spared.
    static async Task Rotate(string parent, string prefix, string current, int keep, string binary)
    {
        var sessions = Directory.GetDirectories(parent, prefix + "*")
            .Where(d => Path.GetFileName(d)[prefix.Length..] is string stamp && stamp.Length == 15 && stamp.All(c => char.IsAsciiDigit(c) || c == '-'))
            .OrderBy(d => Path.GetFileName(d), StringComparer.Ordinal)
            .ToList();
        foreach (string old in sessions.SkipLast(keep))
        {
            if (old == current || DateTime.UtcNow - Directory.GetLastWriteTimeUtc(old) < RotationGrace) continue;
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    if (File.GetAttributes(old).HasFlag(FileAttributes.ReparsePoint)) continue;
                    foreach (string dir in Directory.EnumerateDirectories(old))
                        await CleanStand(binary, dir);
                }
                Directory.Delete(old, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { Console.WriteLine($"could not remove old session {old}: {e.Message}"); }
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

    static async Task<TestResult> RunChild(string binary, string standIn, Scenario scenario, string dir, string? game, string? shared, bool more)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Root };
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) is "dotnet" or "dotnet.exe")
            start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
        start.ArgumentList.Add(binary); start.ArgumentList.Add(standIn); start.ArgumentList.Add("__scenario");
        start.ArgumentList.Add(scenario.Name); start.ArgumentList.Add(dir);
        if (game != null) start.ArgumentList.Add(game);
        if (shared != null)
        {
            start.ArgumentList.Add(shared);
            if (more) start.ArgumentList.Add("continue");
        }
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
        string? last = lines.LastOrDefault(l => l.StartsWith("E2E-Result ", StringComparison.Ordinal));
        if (last != null)
        {
            try { json = JsonNode.Parse(last["E2E-Result ".Length..])?.AsObject(); } catch (System.Text.Json.JsonException) { }
            lines.Remove(last);
        }
        if (json != null)
            return new TestResult(scenario.Name, scenario.Stand, (string)json["status"]!, json["checks"]?.GetValue<int>() ?? 0,
                json["failures"]?.AsArray().Select(f => (string?)f ?? "").ToArray() ?? [], json["error"]?.GetValue<string>(),
                json["blocked"]?.GetValue<string>(), sw.ElapsedMilliseconds, lines.ToArray(), json["commandMs"] as JsonObject);
        // No result line: the scenario crashed or hung. Report the raw output honestly.
        if (err.Length > 0) lines.Add("stderr: " + err.TrimEnd());
        string? fallback = Path.Combine(dir, "E2E-Result.txt");
        if (json == null && File.Exists(fallback))
        {
            string line = File.ReadAllLines(fallback).LastOrDefault(l => l.StartsWith("E2E-Result ", StringComparison.Ordinal)) ?? "";
            if (JsonNode.Parse(line["E2E-Result ".Length..])?.AsObject() is JsonObject recovered)
                return new TestResult(scenario.Name, scenario.Stand, (string)recovered["status"]!, recovered["checks"]?.GetValue<int>() ?? 0,
                    recovered["failures"]?.AsArray().Select(f => (string?)f ?? "").ToArray() ?? [], recovered["error"]?.GetValue<string>(),
                    recovered["blocked"]?.GetValue<string>(), sw.ElapsedMilliseconds, lines.ToArray(), recovered["commandMs"] as JsonObject);
        }
        return new TestResult(scenario.Name, scenario.Stand, status == "timeout" ? "timeout" : "failed", 0, [],
            status == "timeout" ? $"scenario exceeded {scenario.TimeoutMs} ms and was killed (exit {process.ExitCode})" : $"scenario process exited with {process.ExitCode} without E2E-Result",
            null, sw.ElapsedMilliseconds, lines.ToArray());
    }

    static string Summary(List<TestResult> results, string session, string? binary, string version, string? game)
    {
        var text = new StringBuilder();
        text.AppendLine("# E2E summary");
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
        foreach (string requirement in TestDiscovery.Requirements)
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

    static async Task<int> Child(string binary, string standIn, string name, string dir, string? game, string? shared, bool more)
    {
        string root = Environment.GetEnvironmentVariable("CHECKS_ROOT") ?? Directory.GetCurrentDirectory();
        var scenario = TestDiscovery.Load(Sources()).FirstOrDefault(s => s.Name == name) ?? throw new ArgumentException($"Unknown scenario {name}");
        string project = Path.Combine(shared ?? dir, "project"), install = Path.Combine(dir, "install");
        Cli.Configure(root, binary, project, install, dir);
        Cli.GamePath = game;
        LibraryTests.ReuseGame = shared != null && shared != dir;
        LibraryTests.KeepGame = more;
        Directory.SetCurrentDirectory(project);
        Console.SetOut(new Tee(Console.Out));
        Console.WriteLine($"scenario {name} [{scenario.Stand}]: {scenario.Summary}");
        var sw = Stopwatch.StartNew();
        string status = "failed"; string? error = null;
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
            if (!more || status != "passed") await Cli.Cleanup();
        }
        var result = new JsonObject
        {
            ["name"] = name, ["status"] = status, ["checks"] = Cli.Checks,
            ["failures"] = new JsonArray(Cli.Failures.Select(f => (JsonNode)f).ToArray()),
            ["error"] = error, ["blocked"] = status == "blocked" ? Cli.Blocked ?? error : null,
            ["durationMs"] = sw.ElapsedMilliseconds, ["commandMs"] = Cli.CommandTimings()
        };
        Console.Out.Flush();
        await Console.Out.WriteLineAsync("E2E-Result " + result.ToJsonString());
        await Console.Out.FlushAsync();
        // A supervisor left running for a shared session holds this process's standard
        // output pipe past its exit, so the parent's bounded read can come back empty.
        // Mirror the result line into the scenario directory for the parent to fall back to.
        File.WriteAllText(Path.Combine(dir, "E2E-Result.txt"), "E2E-Result " + result.ToJsonString());
        return 0;
    }
}
