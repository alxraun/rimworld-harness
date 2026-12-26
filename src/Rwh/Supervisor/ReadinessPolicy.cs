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
            (!run.Args.Contains("-Headless", StringComparer.OrdinalIgnoreCase) &&
             (bool?)response["capabilities"]?["rendering"] != true))
            return Readiness.Waiting;

        string path = Path.Combine(run.Logs, "Player.log");
        if (SafePath.HasLink(path) || !File.Exists(path)) return Readiness.Waiting;
        using var log = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Readiness.Ready;
    }
}
