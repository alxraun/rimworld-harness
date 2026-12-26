// parents: @.frostline/graph/m-test-discovery.xml
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Rwh.E2ETests;

// One scenario: a named set of checks executed on one stand. Described where it is written,
// by the comment header directly above its method:
//
//   // scenario: run/lifecycle
//   // summary: run → status → stop on a ready Run
//   // requires: sandbox
    //   // timeout: 300            (optional, seconds; default 180)
    //   // serial: timing windows  (optional; the scenario runs alone when --jobs > 1)
    //   // verifies: m-run-admission.admission, m-run-lifecycle.prepare
//   public static async Task RunLifecycle() { ... }
//
// `requires` names what the machine must provide: cli (the rwh binary only), sandbox (the
// product sandbox and the stand-in process), game (a licensed RimWorld via --game-path),
// network (GitHub and SteamCMD). `verifies` cites Frostline statements by FQID; the runner
// refuses to start when an FQID is not in .frostline/graph.
public sealed record Scenario(string Name, string Summary, string[] Requires, string[] Verifies, MethodInfo Method, int TimeoutMs, bool Serial = false)
{
    public string Stand => string.Join("+", Requires);
}

public static class TestDiscovery
{
    public static readonly string[] Requirements = ["cli", "sandbox", "game", "network"];
    public const int DefaultTimeoutMs = 180_000;
    public const int MaxTimeoutSeconds = 3600;

    static readonly Regex Header = new(@"^[ \t]*// scenario: (?<name>[\w./-]+)\r?\n(?<rest>(?:[ \t]*// [a-z]+:[^\r\n]*\r?\n)+)", RegexOptions.Multiline);
    static readonly Regex Field = new(@"^[ \t]*// (?<key>[a-z]+): ?(?<value>[^\r\n]*)", RegexOptions.Multiline);
    static readonly Regex Declaration = new(@"\A\s*public static (?:async )?Task(?:<[^>]+>)? (?<method>\w+)\(", RegexOptions.Singleline);

    // Parses the headers of all sources and binds each to its static method on the class named by the source file.
    public static List<Scenario> Load(IEnumerable<(string File, string Text)> sources)
    {
        var all = new List<Scenario>();
        foreach (var (file, text) in sources)
        {
            foreach (Match h in Header.Matches(text))
            {
                var fields = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (Match f in Field.Matches(h.Groups["rest"].Value))
                {
                    string key = f.Groups["key"].Value, value = f.Groups["value"].Value.Trim();
                    if (!fields.TryAdd(key, value)) throw new InvalidDataException($"{file}: scenario {h.Groups["name"].Value} repeats `{key}`");
                }
                var declaration = Declaration.Match(text[(h.Index + h.Length)..]);
                string name = h.Groups["name"].Value;
                if (!declaration.Success) throw new InvalidDataException($"{file}: scenario {name}: the header is not directly above `public static Task ...`");
                string method = declaration.Groups["method"].Value;
                var type = typeof(TestDiscovery).Assembly.GetType($"{typeof(TestDiscovery).Namespace}.{Path.GetFileNameWithoutExtension(file)}");
                var info = type?.GetMethod(method, BindingFlags.Public | BindingFlags.Static)
                    ?? throw new InvalidDataException($"{file}: scenario {name}: expected public static {method} on a class matching the file name");
                if (!fields.TryGetValue("summary", out var summary)) throw new InvalidDataException($"{file}: scenario {name}: `summary:` is required");
                var requires = Split(fields, "requires", file, name, ["cli"]);
                foreach (string r in requires)
                    if (!Requirements.Contains(r)) throw new InvalidDataException($"{file}: scenario {name}: unknown requirement `{r}` (known: {string.Join(", ", Requirements)})");
                if (requires.Contains("game") && !requires.Contains("sandbox")) throw new InvalidDataException($"{file}: scenario {name}: the game runs inside the sandbox; add `sandbox` to requires");
                var verifies = Split(fields, "verifies", file, name, []);
                if (verifies.Length == 0) throw new InvalidDataException($"{file}: scenario {name}: `verifies:` must cite at least one statement");
                int timeout;
                if (!fields.TryGetValue("timeout", out var t)) timeout = DefaultTimeoutMs;
                else if (int.TryParse(t, out var seconds) && seconds > 0 && seconds <= MaxTimeoutSeconds) timeout = seconds * 1000;
                else throw new InvalidDataException($"{file}: scenario {name}: `timeout:` is in seconds, 1 to {MaxTimeoutSeconds} (got `{t}`)");
                all.Add(new Scenario(name, summary, requires.Order().ToArray(), verifies, info, timeout, fields.ContainsKey("serial")));
            }
        }
        var duplicates = all.GroupBy(s => s.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
        if (duplicates.Length > 0) throw new InvalidDataException("duplicate scenario names: " + string.Join(", ", duplicates));
        return all.OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
    }

    static string[] Split(Dictionary<string, string> fields, string key, string file, string name, string[] fallback)
    {
        if (!fields.TryGetValue(key, out var text)) return fallback;
        return text.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    // Every statement FQID (node-id.statement-id) declared in the graph.
    public static HashSet<string> Statements(string root)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        string dir = Path.Combine(root, ".frostline", "graph");
        if (!Directory.Exists(dir)) return ids;
        foreach (string file in Directory.GetFiles(dir, "*.xml"))
        {
            string node = Path.GetFileNameWithoutExtension(file);
            foreach (var statement in XDocument.Load(file).Root?.Element("statements")?.Elements() ?? [])
                ids.Add(node + "." + statement.Name.LocalName);
        }
        return ids;
    }

    // Walks up from `start` to the directory holding .frostline/graph.
    public static string? RepositoryRoot(string start)
    {
        for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, ".frostline", "graph"))) return dir.FullName;
        return null;
    }
}
