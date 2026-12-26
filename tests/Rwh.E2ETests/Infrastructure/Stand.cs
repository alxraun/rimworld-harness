// parents: @.frostline/graph/p-rwh.xml, @.frostline/graph/m-hooks.xml, @.frostline/graph/m-run-history.xml, @.frostline/graph/m-game-process.xml
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Rwh.E2ETests;

// Builds the separate test installation that `rwh init --game-path` expects:
// the stand-in binary as the RimWorld entry point, Data/Core metadata, Version.txt
// and an Assembly-CSharp.dll placeholder (GameInstallation.Verify).
public static class Install
{
    public const string Version = "1.7.5041";
    public static string Executable => OperatingSystem.IsWindows() ? "RimWorld.exe" : "RimWorld";

    public static string Build(string standIn, string dir, string version = Version)
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        // The stand-in is published as a directory, so the whole publish directory is the installation.
        string exe = Path.Combine(dir, Executable);
        Directory.CreateDirectory(dir);
        foreach (string file in Directory.EnumerateFiles(Path.GetDirectoryName(standIn)!))
            if (!file.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) File.Copy(file, Path.Combine(dir, Path.GetFileName(file)), true);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateDirectory(Path.Combine(dir, "Data", "Core", "About"));
        File.WriteAllText(Path.Combine(dir, "Data", "Core", "About", "About.xml"),
            "<ModMetaData><name>Core</name><author>Ludeon Studios</author><packageId>ludeon.rimworld</packageId>" +
            "<supportedVersions><li>1.7</li></supportedVersions><description>Stand-in Core.</description></ModMetaData>");
        File.WriteAllText(Path.Combine(dir, "Version.txt"), version + " (Win64)" + Environment.NewLine);
        File.WriteAllText(Path.Combine(dir, "Assembly-CSharp.dll"), "");
        // A user mod in the original installation: init must not copy it (m-game-installation.copy).
        Directory.CreateDirectory(Path.Combine(dir, "Mods", "OriginalUserMod", "About"));
        File.WriteAllText(Path.Combine(dir, "Mods", "OriginalUserMod", "About", "About.xml"),
            "<ModMetaData><name>OriginalUserMod</name><packageId>original.usermod</packageId></ModMetaData>");
        return dir;
    }
}

// Per-scenario stand: project files, manifest, OS-portable hooks and Run artifacts.
public static class Stand
{
    public static string SnapshotDirectory(string path)
    {
        if (!Directory.Exists(path)) return "(absent)";
        return string.Join('\n', Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => p.EndsWith("run.lock") ? p + " (lock)" : File.Exists(p) ? $"{p} {new FileInfo(p).Length} {File.GetLastWriteTimeUtc(p):O}" : p + "/"));
    }


    public static string Project => Cli.Project;
    public static string At(string relative) => Path.Combine(Project, relative.Replace('/', Path.DirectorySeparatorChar));
    public static string ScenarioAt(string relative) => Path.Combine(Cli.ScenarioDir, relative.Replace('/', Path.DirectorySeparatorChar));
    // Readers must not block the product's atomic replace or a live game log writer.
    public static string Text(string relative)
    {
        using var fs = new FileStream(At(relative), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd();
    }
    public static string Write(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(relative))!);
        File.WriteAllText(At(relative), text);
        return relative;
    }
    public static string WriteScenario(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ScenarioAt(relative))!);
        File.WriteAllText(ScenarioAt(relative), text);
        return relative;
    }
    public static bool Exists(string relative) => Path.Exists(At(relative));
    public static JsonObject Json(string relative) => JsonNode.Parse(Text(relative))!.AsObject();

    // --- manifest -------------------------------------------------------------------
    public static string Manifest(string yaml)
    {
        File.WriteAllText(At("rwh.yaml"), yaml);
        return yaml;
    }

    // The stand-in never renders: its game arguments always include -Headless.
    public static string[] HeadlessArgs => ["-Headless"];

    // Minimal valid manifest with optional sections; each section is a YAML fragment indented by the caller.
    public static string Yaml(string game = "", string mods = "", string profiles = "  default: []\n", string hooks = "",
        string timeouts = "", string runs = "", string extra = "")
    {
        var text = new StringBuilder();
        if (game == "") game = "  args: [-Headless]\n";
        if (game != "") text.Append("game:\n").Append(game);
        if (mods != "") text.Append("mods:\n").Append(mods);
        text.Append("profiles:\n").Append(profiles);
        if (hooks != "") text.Append("hooks:\n").Append(hooks);
        if (timeouts != "") text.Append("timeouts:\n").Append(timeouts);
        if (runs != "") text.Append("runs:\n").Append(runs);
        text.Append(extra);
        return text.ToString();
    }

    public static string LocalMod(string id, string folder, string? loadAfter = null)
    {
        string dir = At(folder + "/About");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "About.xml"),
            $"<ModMetaData><name>{id}</name><author>Checks</author><packageId>{id}</packageId><supportedVersions><li>1.7</li></supportedVersions>" +
            (loadAfter == null ? "" : $"<loadAfter><li>{loadAfter}</li></loadAfter>") + "</ModMetaData>");
        return folder;
    }

    // --- hooks: generated per OS, the same manifest text on both -------------------------
    public static string Shell(string unix, string windows) => OperatingSystem.IsWindows() ? windows : unix;
    public static string Q(string value) => OperatingSystem.IsWindows() ? "\"" + value.Replace("\"", "\"\"") + "\"" : "'" + value.Replace("'", "'\\''") + "'";
    public static string Sleep(int seconds) => Shell($"sleep {seconds}", $"ping -n {seconds + 1} 127.0.0.1 > NUL");
    // cmd.exe echoes quotes literally; only the tests' simple marker texts are written.
    public static string ShellWrite(string path, string text) => Shell($"echo {Q(text)} > {Q(path)}", $"echo {text}> {Q(path)}");
    public static string ShellAppend(string path, string text) => Shell($"echo {Q(text)} >> {Q(path)}", $"echo {text}>> {Q(path)}");
    public static string ShellExit(int code) => Shell($"exit {code}", $"exit {code}");
    // Windows cmd expands an undefined %NAME% to the literal %NAME%, so guard the reference
    // with `if defined`; the outer group redirects both branches to the file.
    public static string ShellEnv(string name, string path) => Shell($"echo \"{name}=${name}\" > {Q(path)}", $"(if defined {name} (echo {name}=%{name}%) else (echo {name}=)) > {Q(path)}");
    public static string ShellPwd(string path) => Shell($"pwd > {Q(path)}", $"cd > {Q(path)}");
    // Windows `set` prints NAME=value lines; the test parses the name before '='. The old
    // `for /f ... > file` pipeline redirected every iteration separately and kept one name.
    public static string ShellEnvNames(string path) => Shell("env | cut -d= -f1 | sort > " + Q(path), "set > " + Q(path));
    public static string ShellFalse() => Shell("false", "ver > NUL & exit 1");

    // Console.WriteLine in the game/stand-in writes the OS newline; script output is not normalized.
    public static string Nl => Environment.NewLine;

    // A directory link for a game-writable staging name. Windows may deny symlink creation
    // without extra privileges, so fall back to a directory junction (a reparse point as well).
    public static void LinkDirectory(string link, string target)
    {
        try { Directory.CreateSymbolicLink(link, target); }
        catch (Exception e) when (OperatingSystem.IsWindows() && e is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("/c"); start.ArgumentList.Add("mklink"); start.ArgumentList.Add("/J"); start.ArgumentList.Add(link); start.ArgumentList.Add(target);
            using var process = System.Diagnostics.Process.Start(start)!;
            string error = process.StandardError.ReadToEnd();
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new IOException($"Cannot link {link} to {target}: {error}");
        }
    }

    // --- Run artifacts --------------------------------------------------------------------
    public static string State => At(".rwh/state/run.json");
    public static JsonObject? Run() => File.Exists(State) ? JsonNode.Parse(Text(".rwh/state/run.json"))?.AsObject() : null;
    public static string Phase => Run()?["state"]?.GetValue<string>() ?? "idle";
    public static bool Busy() => Phase is "preparing" or "starting" or "running" or "stopping" or "finalizing";
    public static string RunDir(long run) => $".rwh/runs/{run:D4}";
    public static string LatestDir => ".rwh/runs/latest";
    public static long[] RunNumbers() => Directory.Exists(At(".rwh/runs"))
        ? Directory.GetDirectories(At(".rwh/runs")).Select(Path.GetFileName).Where(n => long.TryParse(n, out _)).Select(n => long.Parse(n!)).OrderBy(n => n).ToArray() : [];
    public static string LatestTarget()
    {
        var info = new DirectoryInfo(At(LatestDir));
        string? target = info.LinkTarget;
        if (target != null)
        {
            string name = Path.GetFileName(target.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (long.TryParse(name, out _)) return name;
        }
        // Junctions may not report LinkTarget on every runtime. latest and the numbered
        // directory are the same directory, so their rwh.log content is identical.
        string log = At(LatestDir + "/logs/rwh.log");
        if (File.Exists(log))
        {
            string text = File.ReadAllText(log);
            foreach (long n in RunNumbers().Reverse())
            {
                string candidate = At(RunDir(n) + "/logs/rwh.log");
                if (File.Exists(candidate) && File.ReadAllText(candidate) == text) return n.ToString("D4");
            }
        }
        return "";
    }
    public static JsonObject Args() => Json(LatestDir + "/args.json");
    public static JsonObject? Access() => Exists(LatestDir + "/access.json") ? Json(LatestDir + "/access.json") : null;
    public static string RwhLog() => Text(LatestDir + "/logs/rwh.log");
    public static string PlayerLog() => Text(LatestDir + "/logs/Player.log");
    public static string Execs() => Exists(LatestDir + "/execs.jsonl") ? Text(LatestDir + "/execs.jsonl") : "";
    public static string[] Errors(JsonObject run) => run["errors"]?.AsArray().Select(e => (string?)e!["code"] ?? "").ToArray() ?? [];

    // --- polling --------------------------------------------------------------------------
    public static async Task<bool> WaitUntil(string description, Func<bool> condition, int timeoutMs, int pollMs = 100)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (Cli.Blocked != null) throw new BlockedException(Cli.Blocked);
            if (condition()) { Cli.Check(true, description); return true; }
            await Task.Delay(pollMs);
        }
        Cli.Check(false, description, $"within {timeoutMs} ms", $"phase {Phase}, snapshot {Text(".rwh/state/run.json")}");
        return false;
    }

    public static async Task<bool> WaitPhase(string phase, int timeoutMs = 15000) =>
        await WaitUntil($"run.json reaches phase {phase}", () => Phase == phase, timeoutMs);

    public static async Task<JsonObject> Status() => await Cli.Call("status");

    public static async Task<JsonObject> WaitReady(int timeoutMs = 30000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // The snapshot on disk is polled; one status call then gives the authoritative answer.
        while (sw.ElapsedMilliseconds < timeoutMs && Ready() is null)
        {
            if (Cli.Blocked != null) throw new BlockedException(Cli.Blocked);
            await Task.Delay(50);
        }
        var last = await Status();
        Cli.Check(last["ready"]?.GetValue<bool>() == true, "status confirms readiness", "ready true", last);
        return last;
    }

    // null while the Run is not ready yet (or not accepted); false once it ended without readiness.
    static bool? Ready()
    {
        try
        {
            var run = Run();
            if (run == null) return null;
            if (run["ready"]?.GetValue<bool>() == true) return true;
            return Busy() ? null : false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    // Status polled until execState returns to idle after a cancelled script actually finished.
    public static async Task<bool> WaitExecIdle(int timeoutMs = 15000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var status = await Status();
            if ((string?)status["execState"] == "idle") { Cli.Check(true, "execState returns to idle after the script finished"); return true; }
            if (status["busy"]?.GetValue<bool>() != true) break;
            await Task.Delay(150);
        }
        Cli.Check(false, "execState returns to idle after the script finished", "idle", "not idle before timeout");
        return false;
    }

    // Status polled until execState is one of the expected values; returns the last observed value.
    public static async Task<string?> WaitExecState(string[] states, int timeoutMs = 5000)
    {
        string? last = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            last = (string?)(await Status())["execState"];
            if (states.Contains(last)) return last;
            await Task.Delay(150);
        }
        return last;
    }

    public static JsonArray Node(string[] values) => new(values.Select(v => (JsonNode)v).ToArray());
    public static string Quote(string code) => "\"" + code.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t") + "\"";
}
