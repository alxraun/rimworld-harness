// parents: @.frostline/graph/m-test-discovery.xml
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Rwh.E2ETests;

// Local development selection only. A release always runs the full offline suite.
static class AffectedTests
{
    public static IEnumerable<string> Select(string root, List<Scenario> scenarios, bool withGame)
    {
        var available = scenarios.Where(s => !s.Requires.Contains("network") &&
            (withGame || !s.Requires.Contains("game"))).ToArray();
        string[] Fallback(string reason)
        {
            Console.WriteLine($"affected: {reason}, selecting all available local scenarios");
            return available.Select(s => s.Name).ToArray();
        }

        try
        {
            var files = Git(root, "diff", "--name-only", "-z", "HEAD", "--")
                .Concat(Git(root, "ls-files", "-z", "--others", "--exclude-standard")).ToArray();
            if (files.Length == 0) return Fallback("no uncommitted changes");
            var selected = new HashSet<string>();
            foreach (string file in files)
            {
                if (!file.StartsWith("src/", StringComparison.Ordinal) || !file.EndsWith(".cs", StringComparison.Ordinal))
                    return Fallback("changes outside C# product sources");
                string? header = File.ReadLines(Path.Combine(root, file)).FirstOrDefault();
                var parents = Regex.Matches(header ?? "", @"@\.frostline/graph/([\w-]+)\.xml");
                if (parents.Count == 0) return Fallback("source without contract metadata");
                foreach (Match parent in parents)
                {
                    string prefix = parent.Groups[1].Value + ".";
                    var matches = available.Where(s => s.Verifies.Any(v => v.StartsWith(prefix, StringComparison.Ordinal))).ToArray();
                    if (matches.Length == 0) return Fallback($"no local coverage for {prefix.TrimEnd('.')}");
                    foreach (var scenario in matches) selected.Add(scenario.Name);
                }
            }
            return selected;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return Fallback(e.Message);
        }
    }

    static string[] Git(string root, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new IOException("Git inventory unavailable");
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }
}
