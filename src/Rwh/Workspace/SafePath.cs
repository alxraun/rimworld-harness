// parents: @.frostline/graph/m-local-source.xml, @.frostline/graph/m-mod-sync.xml

namespace Rwh;

static class SafePath
{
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
