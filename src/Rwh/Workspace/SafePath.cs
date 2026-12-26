// parents: @.frostline/graph/m-local-source.xml, @.frostline/graph/m-mod-sync.xml

namespace Rwh;

static class SafePath
{
    // True when any component below the project root is a link: game-controlled
    // directories must never redirect host reads or writes outside them.
    public static bool HasLink(string path)
    {
        string current = Path.GetPathRoot(path) ?? "";
        if (current.Length != 0 && !Path.IsPathFullyQualified(path)) return true;
        foreach (string part in path[current.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".." || OperatingSystem.IsWindows() && part.Contains(':')) return true;
            current = Path.Combine(current, part);
            if (IsLink(current)) return true;
        }
        return false;
    }

    public static bool IsLink(string path)
    {
        var info = new FileInfo(path);
        return info.LinkTarget != null ||
            (info.Attributes != (FileAttributes)(-1) && info.Attributes.HasFlag(FileAttributes.ReparsePoint));
    }

    public static void CheckPath(string path)
    {
        if (HasLink(path)) throw new Failure("IO_ERROR", $"Unsafe linked path: {path}");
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
