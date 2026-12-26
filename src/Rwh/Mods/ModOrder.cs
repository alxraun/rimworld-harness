// parents: @.frostline/graph/m-load-order.xml
using System.Xml.Linq;
using static Rwh.Mods.ModResolver;

namespace Rwh.Mods;

internal static class ModOrder
{
    static IEnumerable<string> Values(XElement? field) =>
        field?.Elements("li").Select(x => x.Value.Trim().ToLowerInvariant()) ?? [];

    internal static string[] Resolve(Plan plan, Dictionary<string, XElement> metadata, string version,
        Action<string> warn, CancellationToken ct)
    {
        var services = new[] { Core }.Concat(plan.Dlc).Append(Runtime).ToArray();
        var nodes = services.Concat(plan.Users.Select(id => id.ToLowerInvariant())).ToArray();
        var indexes = nodes.Select((id, i) => (id, i)).ToDictionary(n => n.id, n => n.i);
        var preferences = new HashSet<(int Before, int After)>();
        Version current = Version.Parse(version.Split(' ')[0]);
        var branch = new Version(current.Major, current.Minor);
        foreach ((string id, int index) in indexes)
        {
            var about = metadata[id];
            var versions = Values(about.Element("supportedVersions"))
                .Select(v => Version.TryParse(v, out var n) ? new Version(n.Major, n.Minor) : null)
                .OfType<Version>().ToArray();
            var older = versions.Where(v => v < branch).ToArray();
            var fallback = versions.Contains(branch) || older.Length == 0 ? null : older.Max();
            if (!plan.Official.ContainsKey(id) && !versions.Contains(branch))
                warn($"{id} does not declare support for RimWorld {branch}.");
            XElement? Field(string name)
            {
                var versions = about.Element(name + "ByVersion");
                return versions?.Element("v" + branch) ??
                    (fallback != null ? versions?.Element("v" + fallback) : null) ?? about.Element(name);
            }

            foreach (var item in Field("modDependencies")?.Elements("li") ?? [])
            {
                string? required = item.Element("packageId")?.Value.Trim().ToLowerInvariant();
                if (required == null) continue;
                if (indexes.TryGetValue(required, out int dependency)) preferences.Add((dependency, index));
                else warn($"{id} requires missing mod {required}.");
            }
            foreach (string other in Values(Field("incompatibleWith")))
                if (indexes.ContainsKey(other)) warn($"{id} is incompatible with {other}.");
            foreach (string other in Values(Field("loadBefore")).Concat(Values(about.Element("forceLoadBefore"))))
                if (indexes.TryGetValue(other, out int after)) preferences.Add((index, after));
            foreach (string other in Values(Field("loadAfter")).Concat(Values(about.Element("forceLoadAfter"))))
                if (indexes.TryGetValue(other, out int before)) preferences.Add((before, index));
        }

        // state = ordered user prefix + subset of inserted services.
        // A preference is charged once, when its earlier endpoint arrives late.
        int count = services.Length;
        int userCount = plan.Users.Length;
        int full = (1 << count) - 1;
        var costs = new int[userCount + 1, full + 1];
        var choices = new int[userCount + 1, full + 1];
        var edges = preferences.ToLookup(p => p.Before, p => p.After);
        for (int prefix = userCount; prefix >= 0; prefix--)
        {
            ct.ThrowIfCancellationRequested();
            for (int mask = full; mask >= 0; mask--)
            {
                if (prefix == userCount && mask == full) continue;
                int best = int.MaxValue;
                // Strict improvement retains the first minimum, with Core,
                // expansions and Runtime considered before the next user.
                for (int slot = 0; slot <= count; slot++)
                {
                    bool user = slot == count;
                    if (user ? prefix == userCount : (mask & 1 << slot) != 0) continue;
                    if (!user && slot > 0 && (mask & 1) == 0) continue;
                    int next = user ? count + prefix : slot;
                    int cost = user ? costs[prefix + 1, mask] : costs[prefix, mask | 1 << slot];
                    foreach (var after in edges[next])
                        if (after < count ? (mask & 1 << after) != 0 : after - count < prefix) cost++;
                    if (cost >= best) continue;
                    best = cost;
                    choices[prefix, mask] = next;
                }
                costs[prefix, mask] = best;
            }
        }

        var result = new string[nodes.Length];
        var positions = new int[nodes.Length];
        for (int i = 0, prefix = 0, mask = 0; i < nodes.Length; i++)
        {
            int next = choices[prefix, mask];
            result[i] = nodes[next];
            positions[next] = i;
            if (next < count) mask |= 1 << next;
            else prefix++;
        }
        foreach (var (before, after) in preferences)
            if (positions[before] > positions[after]) warn($"{nodes[before]} should load before {nodes[after]}.");
        return result;
    }
}
