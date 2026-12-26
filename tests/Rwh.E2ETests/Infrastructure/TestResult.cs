// parents: @.frostline/graph/p-rwh.xml, @.frostline/graph/s-supervisor.xml, @.frostline/graph/s-sandbox.xml, @.frostline/graph/s-protocol.xml
using System.Text.Json.Nodes;

namespace Rwh.E2ETests;

public sealed record TestResult(string Name, string Requires, string Status, int Checks, string[] Failures, string? Error, string? Blocked, long DurationMs, string[] Output, JsonObject? CommandTimings = null)
{
    public JsonObject ToJson(string[]? statements = null) => new()
    {
        ["name"] = Name, ["requires"] = Requires, ["status"] = Status, ["checks"] = Checks,
        ["failures"] = new JsonArray(Failures.Select(f => (JsonNode)f).ToArray()), ["error"] = Error, ["blocked"] = Blocked,
        ["durationMs"] = DurationMs, ["commandMs"] = CommandTimings?.DeepClone(),
        ["statements"] = statements == null ? null : new JsonArray(statements.Select(s => (JsonNode)s).ToArray())
    };
}
