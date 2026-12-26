// parents: @.frostline/graph/m-mod-resolution.xml
using System.Xml;
using System.Xml.Linq;
using static Rwh.SafePath;

namespace Rwh.Mods;

internal static class ModResolver
{
    // Content root of the installation: Data, Mods and Version.txt live under it (the .app bundle on macOS).
    internal static string Game => GameInstallation.Content(Workspace.Install);
    internal static string Working => Game + "/Mods";
    internal const string Core = "ludeon.rimworld";
    internal const string Runtime = "rwh.runtime";
    internal const string RuntimeFolder = "RwhRuntime";
    internal static readonly StringComparer IdComparer = StringComparer.OrdinalIgnoreCase;
    static readonly string[] Expansions =
        ["royalty", "ideology", "biotech", "anomaly", "odyssey"];

    internal static int ExpansionOrder(string id)
    {
        int index = Array.FindIndex(Expansions, e => id == Core + "." + e);
        return index < 0 ? Expansions.Length : index;
    }

    internal static XElement Metadata(string path, string? expected = null)
    {
        if (!File.Exists(path)) throw new Failure("MOD_NOT_FOUND", $"Missing {path}");
        try
        {
            using var input = SafeFile.Source(path);
            var root = XElement.Load(input);
            string? actual = root.Element("packageId")?.Value.Trim();
            if (string.IsNullOrEmpty(actual) || expected != null && !IdComparer.Equals(actual, expected))
                throw new Failure("PACKAGE_ID_MISMATCH", $"{path}: expected {expected ?? "packageId"}, found '{actual}'.");
            return root;
        }
        catch (XmlException e) { throw new Failure("PACKAGE_ID_MISMATCH", $"{path}: {e.Message}"); }
    }

    static Dictionary<string, XElement> OfficialMods()
    {
        string data = Game + "/Data";
        CheckPath(data);
        var official = new Dictionary<string, XElement>(IdComparer);
        foreach (string dir in Directory.EnumerateDirectories(data))
        {
            string path = Path.Combine(dir, "About", "About.xml");
            CheckPath(path);
            if (!File.Exists(path)) continue;
            var metadata = Metadata(path);
            string id = metadata.Element("packageId")!.Value.Trim().ToLowerInvariant();
            if (!official.TryAdd(id, metadata))
                throw new Failure("INVALID_CONFIG", $"Duplicate official packageId {id}.");
        }
        if (!official.ContainsKey(Core)) throw new Failure("MOD_NOT_FOUND", $"Missing Core metadata under {data}.");
        return official;
    }

    internal sealed record Plan(Dictionary<string, XElement> Official, string[] Dlc, string[] Users);

    internal static Plan Select(Manifest m, Selection selection)
    {
        if (!m.Profiles.TryGetValue(selection.Profile, out var profile))
            throw new Failure("PROFILE_NOT_FOUND", $"Unknown profile '{selection.Profile}'.");
        var official = OfficialMods();
        var ids = m.Mods.Keys.ToDictionary(k => k, IdComparer);
        var without = selection.Without.ToHashSet(IdComparer);
        if (without.Contains(Core) || without.Contains(Runtime) || without.Overlaps(selection.With))
            throw new Failure("INVALID_ARGUMENT", "Conflicting --with/--without or removal of Core or RWH Runtime.");
        foreach (string id in ids.Keys)
            if (official.ContainsKey(id) || IdComparer.Equals(id, Runtime) || IdComparer.Equals(id, RuntimeFolder))
                throw new Failure("INVALID_CONFIG", $"Reserved packageId: {id}");

        var dlc = new HashSet<string>(IdComparer);
        if (m.Game.Dlc is ["all"]) dlc.UnionWith(official.Keys.Where(id => id != Core));
        else dlc.UnionWith(m.Game.Dlc);
        var users = new List<string>();
        foreach (string id in profile.Concat(selection.With).Distinct(IdComparer))
        {
            if (without.Contains(id) || IdComparer.Equals(id, Runtime) || IdComparer.Equals(id, Core)) continue;
            if (official.ContainsKey(id)) dlc.Add(id);
            else if (ids.TryGetValue(id, out var key)) users.Add(key);
            else throw new Failure("MOD_NOT_FOUND", $"Unknown mod or DLC: {id}");
        }
        dlc.ExceptWith(without);
        foreach (string id in dlc)
            if (IdComparer.Equals(id, Core) || !official.ContainsKey(id))
                throw new Failure("MOD_NOT_FOUND", $"Required DLC missing: {id}");
        foreach (string id in without)
            if (!ids.ContainsKey(id) && !official.ContainsKey(id) && !m.Game.Dlc.Contains(id, IdComparer) &&
                !Expansions.Any(e => IdComparer.Equals(id, Core + "." + e)))
                throw new Failure("MOD_NOT_FOUND", $"Unknown mod or DLC: {id}");
        return new(official, dlc.Select(id => id.ToLowerInvariant()).OrderBy(ExpansionOrder)
            .ThenBy(id => id, StringComparer.Ordinal).ToArray(), users.ToArray());
    }


}
