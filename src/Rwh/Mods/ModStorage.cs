// parents: @.frostline/graph/m-mod-storage.xml
using System.Text.Json;
using static Rwh.SafePath;
using static Rwh.Mods.ModResolver;

namespace Rwh.Mods;

internal static class ModStorage
{
    internal const string Dependencies = ".rwh/mods";
    internal const string IndexFile = ".rwh/state/mods.json";
    const string Journal = ".rwh/state/mod-publish.json";
    const string Backup = ".rwh/state/mod-backup";
    internal const string Stage = ".rwh/state/mod-stage";
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal sealed record Entry(string? Github, long? Workshop, string Version, string? Asset, string? Sha256,
        string ContentId, Dictionary<string, long> Files)
    {
        public bool Matches(ModSpec spec) => spec.Workshop != null ? Workshop == spec.Workshop :
            spec.Github != null && IdComparer.Equals(Github, spec.Github) && Version == spec.Version &&
            (spec.Asset == null || spec.Asset == Asset) &&
            (spec.Sha256 == null || IdComparer.Equals(spec.Sha256, Sha256));
    }

    internal sealed class Cache
    {
        public Dictionary<string, Entry> Packages { get; set; } = [];
        public Dictionary<string, string> Synced { get; set; } = [];
        public string[]? Pending { get; set; }
        public Guid Generation { get; set; }
    }

    sealed record Publication(string Id, bool HadDirectory, Guid Generation);

    static void SafeName(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id is "." or ".." || id.EndsWith('.') || id.EndsWith(' ') ||
            id.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
            throw new Failure("CACHE_INVALID", $"Unsafe mod directory name: {id}");
    }

    static T Read<T>(string path) where T : class
    {
        CheckPath(path);
        try
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<T>(file, Json) ?? throw new JsonException();
        }
        catch (JsonException) { throw new Failure("CACHE_INVALID", $"Invalid mod state in {path}."); }
    }

    internal static Cache ReadCache()
    {
        CheckPath(Dependencies);
        CheckPath(IndexFile);
        var cache = File.Exists(IndexFile) ? Read<Cache>(IndexFile) : new Cache();
        foreach (var name in cache.Packages.Keys.Concat(cache.Synced.Keys).Concat(cache.Pending ?? []))
            SafeName(name);
        return cache;
    }

    internal static void Write<T>(string path, T value)
    {
        CheckPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        Remove(temp);
        using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
        {
            JsonSerializer.Serialize(file, value, Json);
            file.Flush(true);
        }
        File.Move(temp, path, true);
    }

    internal static Dictionary<string, long> Inventory(string root)
    {
        var files = new Dictionary<string, long>();
        Walk(root);
        return files;
        void Walk(string path)
        {
            if (IsLink(path)) throw new Failure("CACHE_INVALID", $"Unexpected link in mod content: {path}");
            if (Directory.Exists(path))
            {
                foreach (string child in Directory.EnumerateFileSystemEntries(path)) Walk(child);
            }
            else files.Add(Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'), new FileInfo(path).Length);
        }
    }

    internal static bool Complete(string root, Dictionary<string, long> expected)
    {
        if (!Directory.Exists(root) || IsLink(root)) return false;
        try
        {
            foreach ((string name, long length) in expected)
            {
                if (Path.IsPathRooted(name) || name.Split('/', '\\').Contains("..")) return false;
                string path = Path.Combine(root, name);
                CheckPath(path);
                var file = new FileInfo(path);
                if (!file.Exists || file.Length != length) return false;
            }
            return true;
        }
        catch (Failure) { return false; }
    }

    internal static bool Usable(Cache cache, string id, ModSpec spec)
    {
        if (!cache.Packages.TryGetValue(id, out var entry) || !entry.Matches(spec)) return false;
        var root = Path.Combine(Dependencies, id);
        if (!Complete(root, entry.Files)) return false;
        try { Metadata(Path.Combine(root, "About", "About.xml"), id); }
        catch (Failure) { return false; }
        return true;
    }

    // The generation in the atomic index is the commit point. The journal
    // survives both directory renames and is always removed last.
    static void FinishPublication()
    {
        if (!File.Exists(Journal)) return;
        var journal = Read<Publication>(Journal);
        SafeName(journal.Id);
        var dest = Path.Combine(Dependencies, journal.Id);
        var current = ReadCache();
        if (current.Generation == journal.Generation)
            Remove(Backup);
        else if (!journal.HadDirectory || Directory.Exists(Backup))
        {
            Remove(dest);
            if (journal.HadDirectory) Directory.Move(Backup, dest);
        }
        File.Delete(Journal);
    }

    public static void Recover()
    {
        FinishPublication();
        Remove(Stage);
    }

    internal static void Publish(Cache cache, string id, Entry? replacement, string? staged)
    {
        SafeName(id);
        string dest = Path.Combine(Dependencies, id);
        CheckPath(dest);
        CheckPath(Backup);
        Directory.CreateDirectory(Dependencies);
        if (Directory.Exists(dest) && !cache.Packages.ContainsKey(id))
            throw new Failure("CACHE_INVALID", $"Unmanaged directory at {dest}.");
        var journal = new Publication(id, Directory.Exists(dest), Guid.NewGuid());
        Write(Journal, journal);
        try
        {
            if (journal.HadDirectory) Directory.Move(dest, Backup);
            if (staged != null) Directory.Move(staged, dest);
            if (replacement == null) cache.Packages.Remove(id);
            else cache.Packages[id] = replacement;
            cache.Generation = journal.Generation;
            Write(IndexFile, cache);
        }
        finally { FinishPublication(); }
    }

    public static void Reset()
    {
        var cache = ReadCache();
        cache.Synced.Clear();
        cache.Pending = null;
        Write(IndexFile, cache);
    }
}
