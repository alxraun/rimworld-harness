// parents: @.frostline/graph/m-workshop-source.xml
using System.Text.Json;
using System.Text.RegularExpressions;
using static Rwh.Mods.ModStorage;
using static Rwh.Mods.ModResolver;

namespace Rwh.Mods;

internal static class Workshop
{
    // Steam's public metadata has a content handle and update timestamp.
    // Prefer the installed revision when SteamCMD reports it in the ACF.
    internal static async Task<string> WorkshopRevision(long id, CancellationToken ct)
    {
        using var body = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["itemcount"] = "1", ["publishedfileids[0]"] = id.ToString()
        });
        using var response = await GithubReleases.Client.PostAsync(
            "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/", body, ct);
        response.EnsureSuccessStatusCode();
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var item = json.RootElement.GetProperty("response").GetProperty("publishedfiledetails")[0];
        if (item.GetProperty("result").GetInt32() != 1 || item.GetProperty("consumer_app_id").GetInt32() != 294100)
            throw new Failure("SOURCE_UNAVAILABLE", $"Workshop metadata unavailable for {id}.");
        return item.GetProperty("time_updated").ToString();
    }

    internal static async Task InstallWorkshop(Cache cache, string id, ModSpec spec,
        string? steamcmd, string? username, Action<string> log, CancellationToken ct)
    {
        long item = spec.Workshop!.Value;
        string root = Path.Combine(Stage, Guid.NewGuid().ToString("N"));
        await SteamCmd.Run(root, null, item, steamcmd, username, log, ct);
        string workshop = Path.Combine(root, "steamapps", "workshop");
        string source = Path.Combine(workshop, "content", "294100", item.ToString());
        var acf = Path.Combine(workshop, "appworkshop_294100.acf");
        string version = "", manifest = "";
        if (File.Exists(acf))
        {
            var text = await File.ReadAllTextAsync(acf, ct);
            string fields = Regex.Match(text, $"\"{item}\"\\s*\\{{([^}}]*)\\}}").Groups[1].Value;
            version = Regex.Match(fields, "\"timeupdated\"\\s*\"(\\d+)\"").Groups[1].Value;
            manifest = Regex.Match(fields, "\"manifest\"\\s*\"(\\d+)\"").Groups[1].Value;
        }
        if (manifest is "" or "0") manifest = Guid.NewGuid().ToString("N");
        if (version is "" or "0") version = manifest;

        string staged = Path.Combine(root, "mod");
        var local = new LocalSource(source, []);
        Metadata(local.About(), id);
        await local.CopyTo(staged, ct);
        var entry = new Entry(null, item, version, null, null, manifest, Inventory(staged));
        ct.ThrowIfCancellationRequested();
        Publish(cache, id, entry, staged);
    }
}
