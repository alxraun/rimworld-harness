// parents: @.frostline/graph/m-mod-storage.xml
using System.Text.Json;
using static Rwh.Mods.LocalSource;

namespace Rwh.Mods;

public static partial class ModManager
{
    const string Dependencies = ".rwh/mods";
    const string IndexFile = ".rwh/state/mods.json";
    const string Journal = ".rwh/state/mod-publish.json";
    const string Backup = ".rwh/state/mod-backup";
    const string Stage = ".rwh/state/mod-stage";
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    sealed record Entry(string? Github, long? Workshop, string Version, string? Asset, string? Sha256,
        string ContentId, Dictionary<string, long> Files)
    {
        public bool Matches(ModSpec spec) => spec.Workshop != null ? Workshop == spec.Workshop :
            spec.Github != null && IdComparer.Equals(Github, spec.Github) && Version == spec.Version &&
            (spec.Asset == null || spec.Asset == Asset) &&
            (spec.Sha256 == null || IdComparer.Equals(spec.Sha256, Sha256));
    }

    sealed class Cache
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

    static Cache ReadCache()
    {
        CheckPath(Dependencies);
        CheckPath(IndexFile);
        var cache = File.Exists(IndexFile) ? Read<Cache>(IndexFile) : new Cache();
        foreach (var name in cache.Packages.Keys.Concat(cache.Synced.Keys).Concat(cache.Pending ?? []))
            SafeName(name);
        return cache;
    }

    static void Write<T>(string path, T value)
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

    static Dictionary<string, long> Inventory(string root)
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
            else files.Add(Path.GetRelativePath(root, path), new FileInfo(path).Length);
        }
    }

    static bool Complete(string root, Dictionary<string, long> expected)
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

    static bool Usable(Cache cache, string id, ModSpec spec)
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

    static void Publish(Cache cache, string id, Entry? replacement, string? staged)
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

    public static async Task Prepare(Manifest m, string? steamcmd, string? username, Action<string> log, CancellationToken ct)
    {
        var cache = ReadCache();
        var releases = new GithubReleases(Stage, log);
        var remote = m.Mods.Where(p => p.Value.Path == null).ToDictionary();
        try
        {
            foreach ((string id, ModSpec spec) in remote)
            {
                ct.ThrowIfCancellationRequested();
                if (Usable(cache, id, spec)) continue;
                log($"Preparing {id}");
                if (spec.Workshop != null) await InstallWorkshop(cache, id, spec, steamcmd, username, log, ct);
                else
                {
                    var release = await releases.Fetch(spec, ct);
                    string root = release.Find(id);
                    string staged = Path.Combine(Stage, Guid.NewGuid().ToString("N"));
                    await new LocalSource(root, []).CopyTo(staged, ct);
                    var entry = new Entry(spec.Github, null, spec.Version!, release.Asset, release.Hash,
                        release.Hash, Inventory(staged));
                    ct.ThrowIfCancellationRequested();
                    Publish(cache, id, entry, staged);
                }
            }
            foreach (string stale in cache.Packages.Keys.Except(remote.Keys).ToArray())
            {
                ct.ThrowIfCancellationRequested();
                Publish(cache, stale, null, null);
            }
        }
        finally { Remove(Stage); }
    }

    public static async Task<object[]> Update(Manifest m, string[] ids, bool check, string? steamcmd, string? username,
        Action<string> log, Action<string> step, CancellationToken ct)
    {
        var cache = ReadCache();
        var known = m.Mods.Keys.ToDictionary(k => k, IdComparer);
        var selected = ids.Length != 0 ? ids.Distinct(IdComparer) :
            m.Mods.Where(p => p.Value.Path == null && cache.Packages.ContainsKey(p.Key)).Select(p => p.Key);
        var results = new List<object>();
        foreach (string requested in selected)
        {
            ct.ThrowIfCancellationRequested();
            string packageId = known.GetValueOrDefault(requested, requested);
            try
            {
                if (!known.ContainsKey(requested)) throw new Failure("MOD_NOT_FOUND", $"Unknown mod {requested}.");
                ModSpec spec = m.Mods[packageId];
                if (spec.Path != null || !cache.Packages.TryGetValue(packageId, out var record) ||
                    !record.Matches(spec))
                {
                    results.Add(new { packageId, status = "skipped" });
                    continue;
                }
                string current = record.Version;
                if (spec.Workshop != null && !check)
                {
                    step($"downloading {packageId}…");
                    try { await InstallWorkshop(cache, packageId, spec, steamcmd, username, log, ct); }
                    finally { Remove(Stage); }
                    results.Add(new { packageId, status = "updated", current = cache.Packages[packageId].Version });
                }
                else
                {
                    string latest = spec.Github != null ? await GithubReleases.Latest(spec.Github, ct)
                        : await WorkshopRevision(spec.Workshop!.Value, ct);
                    results.Add(new { packageId, status = current == latest ? "current" : "available", current, latest });
                }
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                results.Add(new { packageId, status = "failed", error = (error as Failure)?.Code ??
                    "UPDATE_FAILED", message = error.Message });
                if (!check) cache = ReadCache();
            }
        }
        return results.ToArray();
    }

    public static void Reset()
    {
        var cache = ReadCache();
        cache.Synced.Clear();
        cache.Pending = null;
        Write(IndexFile, cache);
    }
}
