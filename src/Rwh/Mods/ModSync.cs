// parents: @.frostline/graph/m-mod-sync.xml
using System.Xml.Linq;
using Rwh.Protocol;
using static Rwh.SafePath;
using static Rwh.Mods.ModStorage;
using static Rwh.Mods.ModResolver;

namespace Rwh.Mods;

internal static class ModSync
{
    public static async Task<string[]> Sync(Manifest m, Selection selection, string runtimeDir,
        Action<string> warn, CancellationToken ct)
    {
        var plan = Select(m, selection);
        var cache = ReadCache();
        var desired = plan.Users.Append(RuntimeFolder).ToArray();
        bool interrupted = cache.Pending != null;
        cache.Pending = (cache.Pending ?? []).Union(cache.Synced.Keys).Union(desired).ToArray();
        Write(IndexFile, cache);

        CheckPath(Working);
        Directory.CreateDirectory(Working);
        foreach (string stale in cache.Pending.Except(desired))
        {
            ct.ThrowIfCancellationRequested();
            Remove(Path.Combine(Working, stale));
        }

        var synced = new Dictionary<string, string>();
        var metadata = new Dictionary<string, XElement>(IdComparer);
        foreach (string id in plan.Dlc.Prepend(Core)) metadata[id] = plan.Official[id];

        foreach (string folder in desired)
        {
            ct.ThrowIfCancellationRequested();
            var dest = Path.Combine(Working, folder);
            var id = folder == RuntimeFolder ? Runtime : folder;
            bool managed = cache.Synced.TryGetValue(folder, out string? last);
            if (!managed && !interrupted && Path.Exists(dest) && !IsLink(dest))
                throw new Failure("IO_ERROR", $"Unmanaged mod directory at {dest}.");

            if (id != Runtime && m.Mods[id].Path is string path)
            {
                // A previous sync may have stopped between creating the file
                // and setting its time. A pending tree is never reused.
                if (interrupted || last != "local") Remove(dest);
                var spec = m.Mods[id];
                await new LocalSource(path, spec.Include, spec.Exclude).CopyTo(dest, ct);
                synced[folder] = "local";
            }
            else
            {
                string source;
                string version;
                Dictionary<string, long> files;
                if (id == Runtime)
                {
                    source = runtimeDir;
                    version = Wire.Version;
                    files = Inventory(source);
                }
                else
                {
                    if (!Usable(cache, id, m.Mods[id]))
                        throw new Failure("CACHE_INVALID", $"Dependency changed during preparation: {id}");
                    source = Path.Combine(Dependencies, id);
                    var entry = cache.Packages[id];
                    version = entry.ContentId;
                    files = entry.Files;
                }
                if (interrupted || last != version || !Complete(dest, files))
                {
                    Remove(dest);
                    await new LocalSource(source).CopyTo(dest, ct);
                }
                synced[folder] = version;
            }
            var about = Path.Combine(dest, "About", "About.xml");
            CheckPath(about);
            metadata[id] = Metadata(about, id);
        }

        string versionPath = Path.Combine(Game, "Version.txt");
        CheckPath(versionPath);
        string gameVersion = SafeFile.ReadText(versionPath).Trim();
        string[] order = ModOrder.Resolve(plan, metadata, gameVersion, warn, ct);
        WriteConfig(gameVersion, order, plan.Official.Keys.Where(k => k != Core)
            .OrderBy(ExpansionOrder).ThenBy(k => k, StringComparer.Ordinal));
        ct.ThrowIfCancellationRequested();
        cache.Synced = synced;
        cache.Pending = null;
        Write(IndexFile, cache);
        return order;
    }

    // Verse.ModsConfig implicitly activates every expansion missing from
    // knownExpansions, even if absent from activeMods.
    static void WriteConfig(string version, string[] order, IEnumerable<string> known)
    {
        const string dir = ".rwh/game/AppData/Config";
        CheckPath(dir);
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "ModsConfig.xml");
        string temp = path + ".tmp";
        Remove(temp);
        var xml = new XElement("ModsConfigData",
            new XElement("version", version),
            new XElement("activeMods", order.Select(id => new XElement("li", id))),
            new XElement("knownExpansions", known.Select(id => new XElement("li", id))));
        using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            xml.Save(file);
        File.Move(temp, path, true);
    }
}
