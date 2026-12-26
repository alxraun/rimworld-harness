// parents: @.frostline/graph/m-local-source.xml
using System.Text;
using System.Text.RegularExpressions;
using static Rwh.SafePath;

namespace Rwh.Mods;

// Each relative path has two identities: the visible name in Mods and the
// physical source after resolving links. Filters apply to both.
internal sealed class LocalSource(string root, string[]? include = null, string[]? exclude = null)
{
    readonly string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    readonly Regex[] excluded = exclude?.Select(Glob).ToArray() ?? [];
    readonly Regex[]? included = include?.Select(p => Glob(Subtree(p))).ToArray();
    readonly Regex[] ancestors = include?.SelectMany(Ancestors).Distinct().Select(Glob).ToArray() ?? [];
    static readonly StringComparer PathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    static string Subtree(string pattern) => pattern.EndsWith('/') ? pattern + "**" : pattern;

    // For "1.*/Defs/**/*.xml", visit "1.*", "1.*/Defs" and everything below it.
    // A possible parent grants traversal only, never permission to copy a file.
    static IEnumerable<string> Ancestors(string pattern)
    {
        pattern = Subtree(pattern);
        for (int i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == '/') yield return pattern[..i];
            if (pattern[i] == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
            {
                yield return pattern[..(i + 2)];
                yield break;
            }
        }
    }

    static Regex Glob(string pattern)
    {
        var regex = new StringBuilder(@"\A");
        for (int i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == '/' && i == pattern.Length - 1) break;
            if (pattern[i] != '*') regex.Append(Regex.Escape(pattern[i].ToString()));
            else if (i + 1 >= pattern.Length || pattern[i + 1] != '*') regex.Append("[^/]*");
            else if (++i + 1 < pattern.Length && pattern[i + 1] == '/')
            {
                regex.Append("(?:.*/)?");
                i++;
            }
            else regex.Append(".*");
        }
        return new Regex(regex.Append(@"\z").ToString(), RegexOptions.NonBacktracking |
            (PathComparer == StringComparer.OrdinalIgnoreCase ? RegexOptions.IgnoreCase | RegexOptions.CultureInvariant : 0));
    }

    string Relative(string path) => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');

    bool Included(string relative) => included == null || included.Any(r => r.IsMatch(relative));

    [Flags]
    enum EntryKind { None = 0, File = 1, Directory = 2, Both = File | Directory }

    EntryKind Allowed(string relative)
    {
        if (relative.Split('/').Any(p => p.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
            p.Equals(".rwh", StringComparison.OrdinalIgnoreCase)) || excluded.Any(r => r.IsMatch(relative)))
            return EntryKind.None;
        if (included == null) return EntryKind.Both;
        var result = Included(relative) ? EntryKind.File : EntryKind.None;
        if (ancestors.Any(r => r.IsMatch(relative))) result |= EntryKind.Directory;
        return result;
    }

    // Resolve a component at a time, so a link that leaves and re-enters
    // the tree never becomes a permitted source.
    string? Resolve(string path, HashSet<string> resolving)
    {
        var link = new FileInfo(path).LinkTarget;
        if (link == null)
        {
            if (!Path.Exists(path)) throw new Failure("SOURCE_UNAVAILABLE", $"Broken path: {path}");
            return path;
        }
        if (!resolving.Add(path)) throw new Failure("SOURCE_UNAVAILABLE", $"Link cycle: {path}");
        string current;
        string relative;
        if (Path.IsPathFullyQualified(link))
        {
            if (!link.StartsWith(root + Path.DirectorySeparatorChar, PathComparer == StringComparer.Ordinal
                ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
                throw new Failure("SOURCE_UNAVAILABLE", $"Link outside mod: {path}");
            current = root;
            relative = link[(root.Length + 1)..];
        }
        else
        {
            if (Path.IsPathRooted(link))
                throw new Failure("SOURCE_UNAVAILABLE", $"Ambiguous link root: {path}");
            current = Path.GetDirectoryName(path)!;
            relative = link;
        }
        foreach (var component in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (component == ".") continue;
            if (component == "..")
            {
                if (PathComparer.Equals(current, root))
                    throw new Failure("SOURCE_UNAVAILABLE", $"Link outside mod: {path}");
                current = Path.GetDirectoryName(current)!;
                continue;
            }
            if (OperatingSystem.IsWindows() && component.Contains(':'))
                throw new Failure("SOURCE_UNAVAILABLE", $"Invalid link component: {path}");
            current = Path.Combine(current, component);
            if (Allowed(Relative(current)) == EntryKind.None) return null;
            var resolved = Resolve(current, resolving);
            if (resolved == null) return null;
            current = resolved;
        }
        resolving.Remove(path);
        return current;
    }

    (string Path, bool IsDirectory)? Entry(string path, string relative)
    {
        var allowed = Allowed(relative);
        if (allowed == EntryKind.None) return null;
        string physical = Relative(path);
        if (physical != relative) allowed &= Allowed(physical);
        if (allowed == EntryKind.None) return null;
        var actual = Resolve(path, new(PathComparer));
        if (actual == null) return null;
        if (actual != path) allowed &= Allowed(Relative(actual));
        bool directory = Directory.Exists(actual);
        return allowed.HasFlag(directory ? EntryKind.Directory : EntryKind.File) ? (actual, directory) : null;
    }

    public string About()
    {
        if (!Directory.Exists(root)) throw new Failure("MOD_NOT_FOUND", $"Missing mod directory: {root}");
        const string metadata = "About/About.xml";
        if (Entry(Path.Combine(root, "About"), "About") is (var folder, true) &&
            Entry(Path.Combine(folder, "About.xml"), metadata) is (var about, false))
            return about;
        throw new Failure("MOD_NOT_FOUND", $"Local mod filters must allow {metadata} in {root}");
    }

    public Task CopyTo(string location, CancellationToken ct) =>
        CopyTree(root, location, "", new(PathComparer), ct);

    async Task CopyTree(string source, string target, string prefix, HashSet<string> parents, CancellationToken ct)
    {
        if (!parents.Add(source)) throw new Failure("SOURCE_UNAVAILABLE", $"Directory cycle: {source}");
        if (IsLink(target) || File.Exists(target)) Remove(target);
        Directory.CreateDirectory(target);
        var stale = new HashSet<string>(Directory.EnumerateFileSystemEntries(target), PathComparer);
        foreach (string path in Directory.EnumerateFileSystemEntries(source))
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(path);
            string relative = prefix + name;
            if (Entry(path, relative) is not (var actual, var directory)) continue;
            string dest = Path.Combine(target, name);
            stale.Remove(dest);
            if (directory) await CopyTree(actual, dest, relative + "/", parents, ct);
            else
            {
                if (IsLink(dest) || Directory.Exists(dest)) Remove(dest);
                var from = new FileInfo(actual);
                var to = new FileInfo(dest);
                if (to.Exists && to.Length == from.Length && to.LastWriteTimeUtc == from.LastWriteTimeUtc) continue;
                if (to.Exists) Remove(dest);
                await using var input = SafeFile.Source(actual);
                await using (var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write))
                    await input.CopyToAsync(output, ct);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(dest, from.UnixFileMode);
                File.SetLastWriteTimeUtc(dest, from.LastWriteTimeUtc);
            }
        }
        foreach (var path in stale)
        {
            ct.ThrowIfCancellationRequested();
            Remove(path);
        }
        if (prefix.Length > 0 && !Included(prefix) && !Directory.EnumerateFileSystemEntries(target).Any())
            Directory.Delete(target);
        parents.Remove(source);
    }
}
