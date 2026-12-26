// parents: @.frostline/graph/s-runtime.xml, @.frostline/graph/m-dpa.xml, @.frostline/graph/m-adaptation.xml, @.frostline/graph/m-readiness.xml, @.frostline/graph/m-hooks.xml, @.frostline/graph/m-development.xml
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;

namespace Rwh.E2ETests;

internal static class GameFixture
{
    const string HarmonyId = "brrainz.harmony", DpaId = "dubwise.dubsperformanceanalyzer.steam";
    // The suite runs the game -Headless only: no GPU, display or window. Rendering and
    // input are verified manually and are outside the responsibility of tests.
    public static string[] HeadlessArgs => ["-Headless"];
    public static string TestMod => Path.Combine(Cli.Root, "tests", "Rwh.TestMod");
    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    // Defaults: the Steam Workshop copy of brrainz.harmony and a local DPA copy; both overridable by environment.
    public static string Harmony => Environment.GetEnvironmentVariable("RWH_CHECKS_HARMONY") is { Length: > 0 } h ? h : Path.Combine(Home, ".local/share/Steam/steamapps/workshop/content/294100/2009463077");
    public static string Dpa => Environment.GetEnvironmentVariable("RWH_CHECKS_DPA") is { Length: > 0 } d ? d : Path.Combine(Cli.Root, ".work", "runtime", "DPA");
    public static bool DpaAvailable => Directory.Exists(Path.Combine(Dpa, "About")) && Directory.Exists(Harmony);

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

    // The stand of one scenario: a fresh project whose rwh init copies the real installation.
    public static async Task Mount(string? manifest = null)
    {
        Directory.CreateDirectory(Cli.Project);
        File.WriteAllText(Path.Combine(Cli.Project, "rwh.yaml"), manifest ?? Manifest());
        var init = await Cli.Call("init", "--game-path", Cli.GamePath!);
        Cli.Check(init["error"] == null, "stand: rwh init --game-path copies the real installation", "no error", init);
        Cli.Note($"stand {Cli.Project}: source={init["source"]} version={init["version"]}");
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
        string[] all = ["run", "--profile", profile, "--", .. HeadlessArgs, .. gameArgs];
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
                var r = await Exec("Console.WriteLine(Current.ProgramState);", 20);
                if (Out2(r) == "Playing\n") { Cli.Check(true, "quicktest colony reaches Playing"); return true; }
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
    // Windows -Headless still loads content and audio, logging vanilla texture and
    // SubSound resolution noise that the Linux headless path never touches.
    static readonly string[] Benign = ["SteamAPI", "S_API", "steamclient", "Stub!", "dlopen", "with error", "Failed to load module", "Persistent allocation",
        "has no resolvedGrains", "Could not load Texture2D", "Collection cannot init", "did not load any content",
        "MatFrom with null sourceTex", "Could not execute post-long-event action", "Could not load AudioClip", "Grain couldn't resolve",
        "No resolved grains.", "Cannot play", "could not resolve any grains", "Empty solid pawn name list for gender:", "is not yet loaded; file may be invalid",
        "Exception printing ", "Error in WorldGenStep: System.AccessViolationException"];

    public static List<string> Audit(long run, params string[] expectedMarkers)
    {
        string player = Stand.Text(GameFixture.RunLog(run)), rwh = Stand.Text($".rwh/runs/{run:D4}/logs/rwh.log");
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
