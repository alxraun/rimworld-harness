// parents: @.frostline/graph/m-output.xml
using System.Text.Json.Nodes;

namespace Rwh;

static class PlainOutput
{
    static void Line(string text, int color, bool diagnostic = false)
    {
        var stream = diagnostic ? Console.Error : Console.Out;
        bool redirected = diagnostic ? Console.IsErrorRedirected : Console.IsOutputRedirected;
        bool paint = !redirected && Environment.GetEnvironmentVariable("NO_COLOR") == null
            && Environment.GetEnvironmentVariable("TERM") != "dumb";
        stream.WriteLine(paint ? $"\x1b[{color}m{text}\x1b[0m" : text);
    }

    static void Field(string label, object? value)
    {
        if (value != null) Console.WriteLine($"  {label,-14}{value}");
    }

    static void Paths(string title, JsonArray paths)
    {
        Console.WriteLine(title);
        foreach (var path in paths) Console.WriteLine($"  {path}");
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
                if (result[key] != null) Console.Error.WriteLine($"  {key}  {result[key]}");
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
                // exec streams directly from Client.Exec.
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
            Field(log.EndsWith("Player.log", StringComparison.Ordinal) ? "Player log" : "Harness log", log);
        if (r["expectedMods"] is JsonArray expected) Paths("Expected mods:", expected);
        if (r["actualMods"] is JsonArray actual) Paths("Loaded mods:", actual);
        if (r["runError"] is JsonObject fault)
        {
            if ((string?)fault["code"] != error || (string?)fault["message"] != (string?)r["message"])
                Line($"! {run}: {fault["message"]} [{fault["code"]}]", 33, true);
            Details(fault["details"]);
        }
    }

    static void Updates(JsonArray results)
    {
        if (results.Count == 0) Console.WriteLine("No mods to check.");
        foreach (var item in results.OfType<JsonObject>())
        {
            string id = $"{item["packageId"]}";
            if (item["error"] != null)
            {
                Line($"✗ {id}: {item["message"]} [{item["error"]}]", 31, true);
                continue;
            }
            string versions = item["current"]?.ToString() ?? "";
            if (item["latest"] != null && !JsonNode.DeepEquals(item["current"], item["latest"]))
                versions += $" → {item["latest"]}";
            Console.WriteLine($"{id}  {item["status"]}  {versions}".TrimEnd());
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
            string prefix = issue["field"] is {} field ? $"{field}  " : "";
            string code = issue["code"] is {} name ? $" [{name}]" : "";
            Console.Error.WriteLine($"  {prefix}{issue["message"]}{code}");
            Details(issue["details"]);
        }
        else if (details != null) Console.Error.WriteLine($"  {details}");
    }
}
