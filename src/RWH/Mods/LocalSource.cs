// parents: @.frostline/graph/m-local-source.xml
using System.Text;
using System.Text.RegularExpressions;

namespace RWH.Mods;

// Each relative path has two identities: the visible name in Mods and the
// physical source after resolving links. Exclusions apply to both.
internal sealed class LocalSource(string root, string[] exclude)
{
    readonly string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    readonly Regex[] excluded = exclude.Select(Glob).ToArray();
    static readonly StringComparer PathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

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

    bool Omit(string relative) => relative.Split('/').Any(p =>
        p.Equals(".git", StringComparison.OrdinalIgnoreCase) || p.Equals(".rwh", StringComparison.OrdinalIgnoreCase))
        || excluded.Any(r => r.IsMatch(relative));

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
            current = Path.Combine(current, component);
            if (Omit(Path.GetRelativePath(root, current).Replace(Path.DirectorySeparatorChar, '/'))) return null;
            var resolved = Resolve(current, resolving);
            if (resolved == null) return null;
            current = resolved;
        }
        resolving.Remove(path);
        return current;
    }

    public string About()
    {
        if (!Directory.Exists(root)) throw new Failure("MOD_NOT_FOUND", $"Missing mod directory: {root}");
        var folder = Resolve(Path.Combine(root, "About"), new(PathComparer));
        if (folder != null && !Omit("About") && !Omit("About/About.xml") &&
            Resolve(Path.Combine(folder, "About.xml"), new(PathComparer)) is { } about)
            return about;
        throw new Failure("MOD_NOT_FOUND", $"Excluded metadata in {root}");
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
            if (Omit(relative) || Omit(Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/')))
                continue;
            var actual = Resolve(path, new(PathComparer));
            if (actual == null) continue;
            string dest = Path.Combine(target, name);
            stale.Remove(dest);
            if (Directory.Exists(actual)) await CopyTree(actual, dest, relative + "/", parents, ct);
            else
            {
                if (IsLink(dest) || Directory.Exists(dest)) Remove(dest);
                var from = new FileInfo(actual);
                var to = new FileInfo(dest);
                if (to.Exists && to.Length == from.Length && to.LastWriteTimeUtc == from.LastWriteTimeUtc) continue;
                if (to.Exists) Remove(dest);
                await using var input = File.OpenRead(actual);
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
        parents.Remove(source);
    }

    // True when any component below the project root is a link: game-controlled
    // directories must never redirect host reads or writes outside them.
    public static bool HasLink(string relative)
    {
        string current=Environment.CurrentDirectory;
        foreach(string part in relative.Replace('\\','/').Split('/',StringSplitOptions.RemoveEmptyEntries))
        {
            if(part=="..") return true;
            current=Path.Combine(current,part);
            if(IsLink(current)) return true;
        }
        return false;
    }
    public static bool IsLink(string path) => new FileInfo(path).LinkTarget != null ||
        (Path.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint));

    public static void CheckPath(string path)
    {
        string current = "";
        foreach (var part in path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if (IsLink(current)) throw new Failure("IO_ERROR", $"Unsafe linked path: {current}");
        }
    }

    public static void Remove(string path)
    {
        if (IsLink(path))
        {
            if (Directory.Exists(path) || new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.Directory))
                Directory.Delete(path);
            else File.Delete(path);
        }
        else if (Directory.Exists(path))
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(path)) Remove(entry);
            Directory.Delete(path);
        }
        else if (File.Exists(path)) File.Delete(path);
    }
}
