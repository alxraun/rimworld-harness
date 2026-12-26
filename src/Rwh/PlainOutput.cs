// parents: @.frostline/graph/m-output.xml
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Rwh;

static class PlainOutput
{
    static readonly object Gate = new();

    // External metadata (packageIds, versions, remote messages) and diagnostic details may
    // contain control characters; render each as a visible escape so plain output stays
    // one honest line per record. User script output, raw logs and JSON are untouched.
    internal static string Safe(object? value)
    {
        string text = value?.ToString() ?? "";
        if (!text.Any(char.IsControl)) return text;
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
            if (char.IsControl(c)) builder.Append("\\u").Append(((int)c).ToString("x4"));
            else builder.Append(c);
        return builder.ToString();
    }

    static bool Paint(bool diagnostic)
    {
        bool redirected = diagnostic ? Console.IsErrorRedirected : Console.IsOutputRedirected;
        return !redirected && Environment.GetEnvironmentVariable("NO_COLOR") == null
            && Environment.GetEnvironmentVariable("TERM") != "dumb";
    }

    static void Line(string text, int color, bool diagnostic = false)
    {
        text = Safe(text);
        var stream = diagnostic ? Console.Error : Console.Out;
        bool paint = Paint(diagnostic);
        stream.WriteLine(paint ? $"\x1b[{color}m{text}\x1b[0m" : text);
    }

    // Key stages go to stderr, one line each, so stdout stays the result. JSON keeps stderr for
    // --verbose detail only; --quiet hides them. The bullet is dim on a terminal.
    public static void StepLine(Options o, string text)
    {
        if (o.Quiet || o.Json) return;
        lock (Gate)
            Console.Error.Write((Paint(true) ? "\x1b[90m" : "") + "• " + Safe(text) + "…" + (Paint(true) ? "\x1b[0m" : "") + "\n");
    }

    // A warning about the Run while the CLI still waits; like other warnings it stays under --quiet.
    public static void Warning(Options o, string text)
    {
        if (!o.Json) lock (Gate) Line("! " + text, 33, true);
    }

    // A stage that is expected to take time: silent when it ends within the delay, a line with
    // its duration otherwise. On a terminal without -v the open line is rewritten in place;
    // with -v every line ends with a newline so per-item detail cannot append to it.
    public static IDisposable Step(Options o, string text, bool verboseOnly = false) =>
        o.Quiet || o.Json || verboseOnly && !o.Verbose ? Stage.None : new Stage(o, text);

    sealed class Stage : IDisposable
    {
        readonly Options? o;
        readonly string text;
        readonly Stopwatch watch = Stopwatch.StartNew();
        readonly Timer timer;
        bool disposed, shown;

        Stage()
        {
            o = null; text = "";
            timer = new Timer(_ => { });
        }
        public Stage(Options o, string text)
        {
            this.o = o; this.text = Safe(text);
            timer = new Timer(_ => Show(), null, 300, Timeout.Infinite);
        }
        public static readonly Stage None = new();

        void Show()
        {
            lock (Gate)
            {
                if (disposed || o == null) return;
                shown = true;
                bool paint = Paint(true), open = paint && !o.Verbose;
                Console.Error.Write((paint ? "\x1b[90m" : "") + "• " + Safe(text) + "…" + (open ? "" : (paint ? "\x1b[0m" : "") + "\n"));
            }
        }

        public void Dispose()
        {
            if (o == null) return;
            lock (Gate)
            {
                if (disposed) return;
                disposed = true;
                timer.Dispose();
                if (!shown) return;
                string seconds = $" ({watch.Elapsed.TotalSeconds:0.0} s)";
                bool paint = Paint(true);
                if (paint && !o.Verbose) Console.Error.Write($"\x1b[1K\r\x1b[90m• {text}{seconds}\x1b[0m\n");
                else if (o.Verbose) Console.Error.WriteLine($"  ✓ {text}{seconds}");
            }
        }
    }

    static void Field(string label, object? value)
    {
        if (value != null) Console.WriteLine($"  {label,-14}{Safe(value)}");
    }

    static void Paths(string title, JsonArray paths)
    {
        Console.WriteLine(title);
        foreach (var path in paths) Console.WriteLine($"  {Safe(path)}");
    }

    public static void Write(Options? options, JsonObject result)
    {
        string? error = (string?)result["error"];
        if (error != null)
        {
            string message = (string?)result["message"] ?? "Command failed.";
            if (error == "STAND_BUSY" && result["activeRun"] is {} active)
                message = $"Run #{active} is still active.";
            if (error == "RUN_TIMEOUT") Line("! Startup timed out [RUN_TIMEOUT]", 33, true);
            else Line($"✗ {message} [{error}]", 31, true);
            Details(result["details"]);
            if (result["targets"] is JsonArray targets) Paths("Deletion targets:", targets);
            string? hint = error switch
            {
                "RUN_TIMEOUT" => "Startup continues in the background. Check rwh status.",
                "STAND_BUSY" or "EXEC_BUSY" or "EXEC_TIMEOUT" => "Check rwh status.",
                "INVALID_ARGUMENT" => "See rwh --help.",
                "INVALID_CONFIG" => "See rwh --help configuration.",
                "MOD_LIST_MISMATCH" => "The game remains available for inspection.",
                _ => null
            };
            if (hint != null) Console.Error.WriteLine($"  {hint}");
            foreach (string key in new[] { "localVersion", "remoteVersion" })
                if (result[key] != null) Console.Error.WriteLine($"  {key}  {Safe(result[key])}");
        }

        if (result["results"] is JsonArray updates) Updates(updates);
        if (options != null && (result["run"] != null || error == null && options.Command is ("status" or "stop")))
            Session(options, result, error);
        else if (error == null)
        {
            switch (options?.Command)
            {
                case "init":
                    var changed = result["changed"]!.AsArray();
                    if (changed.Count == 0) { Line("✓ Project is up to date", 32); break; }
                    Line(changed.Any(x => (string?)x == "rwh.yaml") ? "✓ Project initialized" : "✓ Project updated", 32);
                    Field("RimWorld", $"{result["version"]} ({result["source"]})");
                    Field("Game", result["game"]);
                    Field("Mods", result["mods"]);
                    Field("Dependencies", result["dependencies"]);
                    Field("Skill", result["skill"]);
                    Field("Changed", string.Join(", ", changed.Select(x => x?.ToString())));
                    break;
                case "reset": Paths("Reset:", result["reset"]!.AsArray()); break;
                case "clean": Paths("Removed:", result["removed"]!.AsArray()); break;
                // exec streams directly from RuntimeClient.Exec.
            }
        }
        if (result["warnings"] is JsonArray warnings)
            foreach (var warning in warnings) Line($"! {warning}", 33, true);
    }

    static void Session(Options options, JsonObject r, string? error)
    {
        bool idle = (string?)r["reason"] == "alreadyIdle";
        if (idle) Console.WriteLine("○ No active session");
        if (r["run"] == null)
        {
            if (!idle) Console.WriteLine("○ No runs yet");
            return;
        }

        string run = $"Run #{r["run"]}";
        string state = (string?)r["state"] ?? "";
        if (error == null && options.Command == "run" && state == "running" && (bool?)r["ready"] == true)
        {
            Line($"✓ {run} ready", 32);
            Field("Profile", options.Selection.Profile);
            if ((string?)r["log"] is string readyLog) Field(LogLabel(readyLog), readyLog);
        }
        else if (error == null && options.Command == "stop" && !idle)
        {
            if ((bool?)r["forced"] == true) Line($"! {run} stopped by force", 33);
            else Line($"✓ {run} stopped", 32);
            Field("Reason", r["reason"]);
        }
        else
        {
            string title = state.Length == 0 ? run : $"{run} · {char.ToUpperInvariant(state[0])}{state[1..]}";
            if (state == "failed") Line($"✗ {title}", 31);
            else Console.WriteLine($"{((bool?)r["busy"] == true ? "●" : "○")} {title}");
            Field("Started", r["startedAt"]);
            if ((bool?)r["responsive"] is bool responding)
                Field("Game", responding ? "Responsive" : "Unresponsive");
            if ((bool?)r["ready"] is bool ready) Field("Reached ready", ready ? "Yes" : "No");
            Field("Script", r["execState"]);
        }
        Field("Game exit", r["exitCode"]);
        if ((string?)r["log"] is string log)
            Field(LogLabel(log), log);
        if (r["expectedMods"] is JsonArray expected) Paths("Expected mods:", expected);
        if (r["actualMods"] is JsonArray actual) Paths("Loaded mods:", actual);
        if (r["runError"] is JsonObject fault)
        {
            if ((string?)fault["code"] != error || (string?)fault["message"] != (string?)r["message"])
                Line($"! {run}: {fault["message"]} [{fault["code"]}]", 33, true);
            Details(fault["details"]);
        }
    }

    static string LogLabel(string log) =>
        log.EndsWith("Player.log", StringComparison.Ordinal) ? "Player log" : "Harness log";

    static void Updates(JsonArray results)
    {
        if (results.Count == 0) Console.WriteLine("No mods to check.");
        foreach (var item in results.OfType<JsonObject>())
        {
            string id = Safe($"{item["packageId"]}");
            if (item["error"] != null)
            {
                Line($"✗ {id}: {item["message"]} [{item["error"]}]", 31, true);
                continue;
            }
            string versions = item["current"]?.ToString() ?? "";
            if (item["latest"] != null && !JsonNode.DeepEquals(item["current"], item["latest"]))
                versions += $" → {item["latest"]}";
            Console.WriteLine($"{id}  {item["status"]}  {Safe(versions)}".TrimEnd());
        }
    }

    static void Details(JsonNode? details)
    {
        if (details is JsonArray list)
        {
            foreach (var item in list) Details(item);
        }
        else if (details is JsonObject issue && issue["message"] != null)
        {
            string prefix = issue["field"] is {} field ? $"{Safe(field)}  " : "";
            string code = issue["code"] is {} name ? $" [{Safe(name)}]" : "";
            Console.Error.WriteLine($"  {prefix}{Safe(issue["message"])}{code}");
            Details(issue["details"]);
        }
        else if (details != null) Console.Error.WriteLine($"  {Safe(details)}");
    }
}
