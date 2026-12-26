// parents: @.frostline/graph/m-mod-resolution.xml, @.frostline/graph/m-mod-storage.xml, @.frostline/graph/m-steamcmd.xml
using static Rwh.Mods.ModStorage;
using static Rwh.Mods.ModResolver;
using static Rwh.Mods.Workshop;
using static Rwh.SafePath;

namespace Rwh.Mods;

public static class ModManager
{
    public static Task InstallGame(string destination, string branch, string? steamcmd, string? username, Action<string> log,
        CancellationToken ct) =>
        SteamCmd.Run(destination, branch, null, steamcmd, username, log, ct);

    public static void Validate(Manifest m, Selection? selection, string? steamcmd)
    {
        var issues = new List<Failure>();
        void Check(Action check)
        {
            try { check(); }
            catch (Failure error) { issues.Add(error); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { issues.Add(new Failure("IO_ERROR", error.Message)); }
        }
        if (selection is not null)
        {
            Plan? plan = null;
            Check(() => plan = Select(m, selection));
            foreach (string id in plan?.Users ?? [])
            {
                var spec = m.Mods[id];
                if (spec.Path != null) Check(() => Metadata(new LocalSource(spec.Path, spec.Include, spec.Exclude).About(), id));
            }
        }
        var cache = ReadCache();
        if (m.Mods.Any(p => p.Value.Workshop != null && !Usable(cache, p.Key, p.Value)))
            Check(() => SteamCmd.Executable(steamcmd));
        if (issues.Count == 1) throw issues[0];
        if (issues.Count > 1) throw new Failure("INVALID_CONFIG", "Several mod dependencies are invalid.",
            issues.Select(e => new {code = e.Code, message = e.Message}).ToArray());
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
                    await new LocalSource(root).CopyTo(staged, ct);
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
}
