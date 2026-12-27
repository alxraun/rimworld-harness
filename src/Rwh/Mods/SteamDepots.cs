// parents: @.frostline/graph/m-steamcmd.xml, @.frostline/graph/m-game-installation.xml
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Rwh.Mods;

internal static class SteamDepots
{
    record Depot(string Id, string Manifest, string? Dlc);

    static Failure Unavailable(string message) => new("SOURCE_UNAVAILABLE", message);

    public static async Task Install(string app, string branch, string destination,
        Func<List<string>, Task<string>> query, Action<string> log)
    {
        string info = await query(["+app_info_update", "1", "+app_info_print", app]);
        var candidates = Select(info, branch).ToArray();
        if (!candidates.Any(d => d.Dlc == null))
            throw Unavailable($"No native RimWorld depot with a public manifest for branch '{branch}'.");

        var dlcs = candidates.Select(d => d.Dlc).OfType<string>().Distinct().ToArray();
        HashSet<string> owned = [];
        if (dlcs.Length > 0)
        {
            var licenses = await query([.. dlcs.SelectMany(id => new[] { "+licenses_for_app", id })]);
            owned = Owned(licenses, dlcs);
        }

        // Each command names a manifest and the same fresh staging root. SteamCMD's
        // app_update would additionally synchronize the account's Workshop subscriptions.
        List<string> commands = [];
        List<string> pending = [];
        foreach (var depot in candidates.Where(d => d.Dlc == null || owned.Contains(d.Dlc)))
        {
            log($"Downloading depot {depot.Id} (manifest {depot.Manifest})");
            commands.AddRange(["+download_depot", app, depot.Id, depot.Manifest, "0", destination]);
            pending.Add(depot.Manifest);
        }
        string response = await query(commands);
        foreach (Match match in Regex.Matches(response, @"(?im)^\s*Depot download complete\s*:.*?\(manifest ([0-9]+)\)"))
            pending.Remove(match.Groups[1].Value);
        if (pending.Count != 0)
            throw Unavailable($"SteamCMD did not confirm depot manifest {pending[0]}.");
    }

    // A package can cover multiple apps. Only explicit negative answers mean
    // the user lacks a license. Truncated or unfamiliar replies must fail init.
    static HashSet<string> Owned(string response, string[] apps)
    {
        var owned = new HashSet<string>();
        foreach (Match match in Regex.Matches(response, @"(?im)^\s*- Apps\s*:\s*([0-9, ]+)"))
            owned.UnionWith(match.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        foreach (string id in apps)
            if (!owned.Contains(id) && !Regex.IsMatch(response, $@"(?im)^\s*No active license found for appID {id}\.\s*$"))
                throw Unavailable($"SteamCMD did not report a license status for app {id}.");
        return owned;
    }

    static IEnumerable<Depot> Select(string info, string branch)
    {
        string os = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
        string cpu = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        foreach (var (id, value) in ReadDepots(info))
        {
            if (!Id(id) || value is not JsonObject depot) continue;
            var config = depot["config"] as JsonObject;
            string? systems = config?["oslist"]?.ToString();
            if (!string.IsNullOrEmpty(systems) && !systems.Split(',', StringSplitOptions.TrimEntries).Contains(os)) continue;
            if (config?["osarch"]?.ToString() is { Length: > 0 } bits && bits != (Environment.Is64BitProcess ? "64" : "32")) continue;
            if (config?["oscpu"]?.ToString() is { Length: > 0 } arch && arch != cpu) continue;
            if (depot["manifests"] is not JsonObject manifests || manifests[branch] is not JsonObject manifest) continue;
            string? gid = manifest["gid"]?.ToString(), dlc = depot["dlcappid"]?.ToString();
            if (!Id(gid) || dlc != null && !Id(dlc)) throw Unavailable($"Invalid Steam metadata for depot {id}.");
            yield return new Depot(id, gid!, dlc);
        }
    }

    static bool Id(string? text) => ulong.TryParse(text, System.Globalization.NumberStyles.None,
        System.Globalization.CultureInfo.InvariantCulture, out var id) && id != 0;

    // app_info_print emits quoted KeyValues mixed with client diagnostics.
    // Parse just the depots object, keeping branch names literal.
    static JsonObject ReadDepots(string info)
    {
        var start = Regex.Match(info, """(?m)^\s*"depots"\s*\{""");
        if (!start.Success) throw Unavailable("SteamCMD returned no depot metadata.");
        var token = new Regex("""\G\s*(?:"((?:[^"\\]|\\.)*)"|([{}]))""");
        var current = new JsonObject();
        Stack<JsonObject> parents = [];
        string? key = null;
        for (var m = token.Match(info, start.Index + start.Length); m.Success; m = m.NextMatch())
        {
            if (m.Groups[1].Success)
            {
                var text = m.Groups[1].Value;
                if (key == null) { key = text; continue; }
                current[key] = text;
                key = null;
            }
            else if (m.Groups[2].Value == "{" && key != null)
            {
                parents.Push(current);
                var child = new JsonObject();
                current[key] = child;
                current = child;
                key = null;
            }
            else if (m.Groups[2].Value == "}" && key == null)
            {
                if (parents.Count == 0) return current;
                current = parents.Pop();
            }
            else break;
        }
        throw Unavailable("Invalid or incomplete SteamCMD depot metadata.");
    }
}
