// parents: @.frostline/graph/m-readiness.xml, @.frostline/graph/m-game-process.xml
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rwh.Supervisor;

enum Readiness { Waiting, Ready, Mismatch }

static class ReadinessPolicy
{
    public static Readiness Evaluate(RunState run, JsonObject response, out string[]? actual)
    {
        actual = null;
        if ((bool?)response["initialized"] != true || response["orderedMods"] is not JsonArray order)
            return Readiness.Waiting;
        actual = order.Deserialize<string[]>()!;
        if (!actual.SequenceEqual(run.ExpectedMods, StringComparer.OrdinalIgnoreCase))
            return Readiness.Mismatch;
        if ((bool?)response["adapted"] != true ||
            response["capabilities"] is not JsonObject capabilities ||
            ((bool?)capabilities["headless"] != true && (bool?)capabilities["rendering"] != true))
            return Readiness.Waiting;

        // A missing or unreadable log is transient during game startup.
        try { using var log = SafeFile.Log(run.Logs, write:false); }
        catch (IOException) { return Readiness.Waiting; }
        return Readiness.Ready;
    }
}
