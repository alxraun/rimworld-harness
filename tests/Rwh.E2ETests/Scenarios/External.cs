// parents: @.frostline/graph/ss-mod-sources.xml
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Rwh.E2ETests;

// Network checks against real GitHub Releases, Steam Workshop and SteamCMD.
// No mocks: every check talks to the public service and inspects the stand on disk.
// See tests/README.md for the environment that selects the sources.
public static class External
{
    static readonly string[] Blocked = ["HTTPS_PROXY", "HTTP_PROXY", "ALL_PROXY", "https_proxy", "http_proxy", "all_proxy"];
    static readonly List<string> Seen = [];

    static string Cwd => Environment.CurrentDirectory;
    static string At(string relative) => Path.Combine(Cwd, relative);
    static string? Opt(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
    static string Env(string name, string fallback) => Opt(name) ?? fallback;
    static string Text(string relative) => File.ReadAllText(At(relative));
    static JsonObject Call(params string[] args)
    {
        JsonObject response = Cli.Call(args).GetAwaiter().GetResult();
        Seen.Add(response.ToJsonString());
        return response;
    }
    static JsonObject Fail(string code, params string[] args)
    {
        JsonObject response = Cli.Fail(code, args).GetAwaiter().GetResult();
        Seen.Add(response.ToJsonString());
        return response;
    }
    static void Skip(string reason)
    {
        Cli.Check(File.Exists(Path.Combine(Cli.Root, "tests", "README.md")), "tests/README.md documents external runs");
        Console.WriteLine($"SKIP {reason} (tests/README.md)");
    }
    static string Manifest(string mods) => "profiles:\n  default: []\nmods:\n" + mods;
    static string Write(string name, string text)
    {
        File.WriteAllText(At(name), text);
        return name;
    }
    static string Q(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";

    static XElement About(string id) => XElement.Load(At($".rwh/mods/{id}/About/About.xml"));
    static string PackageId(string id) => About(id).Element("packageId")!.Value.Trim();
    static JsonObject Entry(string id) => JsonNode.Parse(Text(".rwh/state/mods.json"))!.AsObject()["packages"]![id]!.AsObject();
    static bool Stored(string id) => Directory.Exists(At($".rwh/mods/{id}"));
    static void NoLeftovers() => Cli.Check(!Directory.Exists(At(".rwh/state/mod-stage")) &&
        !Directory.Exists(At(".rwh/state/mod-backup")) && !File.Exists(At(".rwh/state/mod-publish.json")) &&
        !Directory.Exists(At(".rwh/game/Incoming")) && !Directory.Exists(At(".rwh/game/Previous")),
        "temporary stage, backup and journal directories are removed");
    // Version.txt sits at the installation root, inside the .app bundle on macOS.
    public static string InstallVersionPath()
    {
        string bundle = Path.Combine(".rwh/game/RimWorld", "RimWorld.app", "Version.txt");
        return File.Exists(At(bundle)) ? bundle : ".rwh/game/RimWorld/Version.txt";
    }
    static string GameVersion() => Regex.Match(Text(InstallVersionPath()), @"\d+\.\d+(?:\.\d+)*").Value;

    // Nothing derived from the Steam secret may reach stand files or CLI output.
    static void NoSecret(params string?[] values)
    {
        string[] needles = values.Where(v => v != null).Select(v => v!).Distinct().ToArray();
        if (needles.Length == 0) return;
        int files = 0;
        foreach (string path in Directory.EnumerateFiles(At(".rwh"), "*", SearchOption.AllDirectories))
        {
            files++;
            string text = Encoding.Latin1.GetString(File.ReadAllBytes(path));
            foreach (string needle in needles)
                Cli.Check(!text.Contains(needle, StringComparison.Ordinal), $"secret leaked into {path}");
        }
        foreach (string response in Seen)
            foreach (string needle in needles)
                Cli.Check(!response.Contains(needle, StringComparison.Ordinal), $"secret leaked into CLI output: {response}");
        Cli.Check(files > 0, "stand files exist to scan for secrets");
    }

    static string? SteamCmd()
    {
        string name = OperatingSystem.IsWindows() ? "steamcmd.exe" : "steamcmd";
        string?[] candidates = [Opt("RWH_CHECKS_STEAMCMD"), Opt("RWH_STEAMCMD_PATH"),
            ..(Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(d => Path.Combine(d, name))];
        return candidates.Where(p => p != null && File.Exists(p)).Select(p => Path.GetFullPath(p!)).FirstOrDefault();
    }

    public static Task Run(string name) => name switch
    {
        "github" => Github(),
        "workshop" => Workshop(),
        "steam" => Steam(),
        _ => throw new ArgumentException($"Unknown external scenario {name}", nameof(name))
    };

    // Real GitHub Releases: single-archive auto-selection, pinned digest, exact tag,
    // false packageId, missing and ambiguous assets, offline reuse, update-mods.
    static async Task Github()
    {
        string repo = Env("RWH_CHECKS_GITHUB_REPO", "edbmods/EdBPrepareCarefully");
        string tag = Env("RWH_CHECKS_GITHUB_TAG", "v1.6.2");
        string id = Env("RWH_CHECKS_GITHUB_ID", "EdB.PrepareCarefully");
        string oldTag = Env("RWH_CHECKS_GITHUB_OLD_TAG", "v1.6.1");
        string? asset = Opt("RWH_CHECKS_GITHUB_ASSET");
        string? sha = Opt("RWH_CHECKS_GITHUB_SHA256");
        var ambiguous = Env("RWH_CHECKS_GITHUB_AMBIGUOUS", "pardeike/Harmony@v2.4.3").Split('@', 2);
        string fake = id + ".fake";
        await Cli.InitStand();

        string Source(string version, string? name = null, string? sum = null) =>
            $"    github: {repo}\n    version: {Q(version)}\n" + (name == null ? "" : $"    asset: {name}\n") +
            (sum == null ? "" : $"    sha256: {sum}\n");

        // 1. Pinned tag, single supported archive selected automatically.
        string main = Write("external-main.yaml", Manifest($"  {id}:\n" + Source(tag, asset, sha)));
        JsonObject init = Call("--config", main, "init");
        Cli.Check((string?)init["dependencies"] == ".rwh/mods/" && (string?)init["game"] == ".rwh/game/RimWorld/",
            $"init reports stand paths: {init}");
        Cli.Check(Stored(id) && string.Equals(PackageId(id), id, StringComparison.OrdinalIgnoreCase),
            $"{id} is stored with matching About/About.xml");
        var entry = Entry(id);
        string storedAsset = (string)entry["asset"]!;
        string storedSha = (string)entry["sha256"]!;
        Cli.Check(string.Equals((string?)entry["github"], repo, StringComparison.OrdinalIgnoreCase) &&
            (string?)entry["version"] == tag && Regex.IsMatch(storedSha, "^[0-9a-f]{64}$") &&
            (asset == null || asset == storedAsset) && entry["files"]!["About/About.xml"] != null,
            $"index records source, tag, asset and digest: {entry}");
        if (repo == "edbmods/EdBPrepareCarefully")
            Cli.Check(File.Exists(At($".rwh/mods/{id}/1.6/Assemblies/EdBPrepareCarefully.dll")), "archive content is extracted at the mod root");
        string config = At(".rwh/game/AppData/Config/ModsConfig.xml");
        Cli.Check(!Directory.Exists(At($".rwh/game/RimWorld/Mods/{id}")) &&
            (!File.Exists(config) || !File.ReadAllText(config).Contains(id, StringComparison.OrdinalIgnoreCase)),
            "prepared dependency is neither synced nor activated by init");
        NoLeftovers();
        // Independent integrity check against the real asset.
        using var http = new HttpClient { DefaultRequestHeaders = { { "User-Agent", "RimWorldHarness-Checks" } } };
        using var release = JsonDocument.Parse(await http.GetStringAsync($"https://api.github.com/repos/{repo}/releases/tags/{Uri.EscapeDataString(tag)}"));
        var assets = release.RootElement.GetProperty("assets").EnumerateArray()
            .Where(a => Regex.IsMatch(a.GetProperty("name").GetString()!, @"\.(zip|tar\.gz|tgz)$", RegexOptions.IgnoreCase)).ToArray();
        var chosen = assets.Single(a => a.GetProperty("name").GetString() == storedAsset);
        byte[] bytes = await http.GetByteArrayAsync(chosen.GetProperty("browser_download_url").GetString());
        string actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Cli.Check(actual == storedSha, $"stored digest equals the downloaded archive digest {actual}");
        if (chosen.TryGetProperty("digest", out var digest)) Cli.Check(digest.GetString() == "sha256:" + actual, "GitHub digest agrees");

        // 2. Repeat init reuses the copy without a single request. A dead proxy proves it:
        //    the same command fails for anything that would need the network.
        string[] saved = Blocked.Select(b => b + "\0" + Environment.GetEnvironmentVariable(b)).ToArray();
        foreach (string b in Blocked) Environment.SetEnvironmentVariable(b, "http://127.0.0.1:9");
        DateTimeOffset written = File.GetLastWriteTimeUtc(At(".rwh/state/mods.json"));
        string before = Text(".rwh/state/mods.json");
        try
        {
            JsonObject again = Call("--config", main, "init");
            Cli.Check(again["changed"] is JsonArray { Count: 0 } && Text(".rwh/state/mods.json") == before &&
                File.GetLastWriteTimeUtc(At(".rwh/state/mods.json")) == written, $"unchanged stand: {again}");
            Fail("SOURCE_UNAVAILABLE", "--config", Write("external-fake.yaml", Manifest($"  {fake}:\n" + Source(tag))), "init");
            Cli.Check(!Stored(fake) && Stored(id), "failed download publishes nothing and keeps the existing copy");
        }
        finally { Restore(saved); }

        // 3. Explicit asset and digest match the saved choice; a wrong expected digest fails and keeps the copy.
        Call("--config", Write("external-pinned.yaml", Manifest($"  {id}:\n" + Source(tag, storedAsset, storedSha))), "init");
        Cli.Check(Text(".rwh/state/mods.json") == before, "explicit matching asset and digest reuse the copy");
        string wrong = (storedSha[0] == '0' ? "1" : "0") + storedSha[1..];
        Fail("CHECKSUM_MISMATCH", "--config", Write("external-wrong.yaml", Manifest($"  {id}:\n" + Source(tag, storedAsset, wrong))), "init");
        Cli.Check(Stored(id) && Text(".rwh/state/mods.json") == before, "checksum mismatch keeps the previous copy and index");
        NoLeftovers();

        // 4. False packageId: the archive is fetched but has no such About/About.xml.
        JsonObject mismatch = Fail("PACKAGE_ID_MISMATCH", "--config", Write("external-fake.yaml", Manifest($"  {fake}:\n" + Source(tag))), "init");
        Cli.Check(((string?)mismatch["message"])!.Contains(fake) && !Stored(fake) && Stored(id) && Text(".rwh/state/mods.json") == before,
            "false packageId is rejected without pruning or publishing: {mismatch}");
        NoLeftovers();

        // 5. Missing asset lists the real archives; several archives require an explicit choice before any download.
        JsonObject missing = Fail("ASSET_NOT_FOUND", "--config", Write("external-missing.yaml", Manifest($"  {id}:\n" + Source(tag, "Missing.zip"))), "init");
        string list = (string)missing["message"]!;
        Cli.Check(list.Contains(repo) && list.Contains(tag) && assets.All(a => list.Contains(a.GetProperty("name").GetString()!)),
            $"ASSET_NOT_FOUND names repository, tag and archives: {list}");
        var many = JsonDocument.Parse(await http.GetStringAsync(
            $"https://api.github.com/repos/{ambiguous[0]}/releases/tags/{Uri.EscapeDataString(ambiguous[1])}")).RootElement.GetProperty("assets")
            .EnumerateArray().Where(a => Regex.IsMatch(a.GetProperty("name").GetString()!, @"\.(zip|tar\.gz|tgz)$", RegexOptions.IgnoreCase)).ToArray();
        Cli.Check(many.Length >= 2, $"{ambiguous[0]}@{ambiguous[1]} still publishes several archives");
        JsonObject ambiguousResponse = Fail("ASSET_AMBIGUOUS", "--config", Write("external-ambiguous.yaml",
            Manifest($"  brrainz.harmony:\n    github: {ambiguous[0]}\n    version: {Q(ambiguous[1])}\n")), "init");
        list = (string)ambiguousResponse["message"]!;
        Cli.Check(many.All(a => list.Contains(a.GetProperty("name").GetString()!)) && !Stored("brrainz.harmony"),
            $"ASSET_AMBIGUOUS lists every archive without downloading: {list}");
        NoLeftovers();

        // 5b. Optional: an older tag is replaced by one current tree and update-mods reports the newer release.
        if (oldTag != tag)
        {
            Call("--config", Write("external-old.yaml", Manifest($"  {id}:\n" + Source(oldTag, asset))), "init");
            Cli.Check((string?)Entry(id)["version"] == oldTag && Stored(id), "tag change replaces the copy with one current tree");
            NoLeftovers();
            JsonObject update = Call("--config", "external-old.yaml", "update-mods", id);
            var result = update["results"]![0]!;
            string status = (string)result["status"]!;
            Cli.Check(status is "current" or "available" && (string?)result["current"] == oldTag &&
                (string?)result["latest"] is { Length: > 0 } latest && (status == "current" || latest != oldTag) &&
                (string?)Entry(id)["version"] == oldTag, $"update-mods reports GitHub without changing the tag: {update}");
            Cli.Check((string?)Call("--config", "external-old.yaml", "update-mods", "--check", id)["results"]![0]!["status"] == status, "--check reports the same status");
            JsonObject partial = Fail("UPDATE_FAILED", "--config", "external-old.yaml", "update-mods", id, "nobody.unknown");
            var results = partial["results"]!.AsArray();
            Cli.Check(results.Count == 2 && (string?)results[0]!["packageId"] == id && (string?)results[0]!["status"] == status &&
                (string?)results[1]!["error"] == "MOD_NOT_FOUND" && (string?)results[1]!["status"] == "failed",
                $"partial failure keeps the result of the other source: {partial}");
            Call("--config", main, "init");
            Cli.Check((string?)Entry(id)["version"] == tag, "return to the pinned tag");
        }
        Console.WriteLine($"PASS github {repo}@{tag} ({storedAsset})");
    }

    static void Restore(string[] saved)
    {
        foreach (string pair in saved)
        {
            var split = pair.Split('\0', 2);
            Environment.SetEnvironmentVariable(split[0], split[1] == "" ? null : split[1]);
        }
    }

    // Real Steam Workshop item through the host SteamCMD. Requires RWH_CHECKS_WORKSHOP and RWH_CHECKS_WORKSHOP_ID.
    static async Task Workshop()
    {
        string? item = Opt("RWH_CHECKS_WORKSHOP"), id = Opt("RWH_CHECKS_WORKSHOP_ID");
        string? steamcmd = SteamCmd();
        if (item == null || id == null) { Skip("set RWH_CHECKS_WORKSHOP=<publishedfileid> and RWH_CHECKS_WORKSHOP_ID=<packageId>"); return; }
        if (!long.TryParse(item, out long published) || published <= 0) throw new ArgumentException("RWH_CHECKS_WORKSHOP must be a positive integer");
        if (steamcmd == null) { Skip("SteamCMD not found: set RWH_CHECKS_STEAMCMD, RWH_STEAMCMD_PATH or PATH"); return; }
        await Cli.InitStand();
        string main = Write("external-workshop.yaml", Manifest($"  {id}:\n    workshop: {item}\n"));

        Call("--config", main, "init");
        Cli.Check(Stored(id) && string.Equals(PackageId(id), id, StringComparison.OrdinalIgnoreCase),
            $"Workshop item {item} provides About/About.xml for {id}");
        var entry = Entry(id);
        string content = (string)entry["contentId"]!;
        string about = Text($".rwh/mods/{id}/About/About.xml");
        DateTimeOffset stamp = File.GetLastWriteTimeUtc(At($".rwh/mods/{id}/About/About.xml"));
        Cli.Check(entry["workshop"]!.GetValue<long>() == published && content.Length > 0 && (string?)entry["github"] == null,
            $"index records the Workshop source and a content id: {entry}");
        NoLeftovers();

        Call("--config", main, "init");
        Cli.Check((string?)Entry(id)["contentId"] == content && File.GetLastWriteTimeUtc(At($".rwh/mods/{id}/About/About.xml")) == stamp,
            "init does not touch a healthy prepared Workshop entry");

        JsonObject update = Call("--config", main, "update-mods", id);
        string updated = Entry(id)["contentId"]!.GetValue<string>() ?? "";
        // A Steam manifest from the ACF is a reliable revision and stays the same; without one each download gets a new id.
        Cli.Check((string?)update["results"]![0]!["status"] == "updated" && (updated != content || Regex.IsMatch(updated, @"^\d+$")) &&
            updated.Length > 0 && Text($".rwh/mods/{id}/About/About.xml") == about,
            $"update-mods reloads the item with the manifest of the download, or a new content id, while the About version is unchanged: {update}");
        content = updated;
        var check = Call("--config", main, "update-mods", "--check", id)["results"]![0]!;
        Cli.Check((string?)check["status"] is "current" or "available" && (string?)check["current"] == (string?)Entry(id)["version"] &&
            check["latest"] is JsonValue && Regex.IsMatch(check["latest"]!.GetValue<string>(), @"^\d+$") &&
            (string?)Entry(id)["contentId"] == content, $"--check reads Workshop metadata without installing: {check}");

        string fake = id + ".fake";
        Fail("PACKAGE_ID_MISMATCH", "--config", Write("external-workshop-fake.yaml", Manifest($"  {fake}:\n    workshop: {item}\n")), "init");
        Cli.Check(!Stored(fake) && Stored(id) && (string?)Entry(id)["contentId"] == content,
            "false packageId for the same item is rejected and keeps the real entry");
        NoLeftovers();
        NoSecret(Opt("RWH_STEAM_CONFIG_BASE64"));
        Console.WriteLine($"PASS workshop {item} as {id}");
    }

    // Real SteamCMD. Auth refusal runs without a license; the game download needs RWH_CHECKS_STEAM=1 and RWH_CHECKS_STEAM_USERNAME.
    // Tool selection and the anonymous Workshop path are verified without the network by steamcmd/*.
    // Verifies: m-steamcmd.executable, m-steamcmd.session, m-steamcmd.secrecy, m-steamcmd.verify-secret
    static async Task Steam()
    {
        string? steamcmd = SteamCmd();
        await Cli.InitStand();
        if (steamcmd == null) { Skip("SteamCMD not found: set RWH_CHECKS_STEAMCMD, RWH_STEAMCMD_PATH or PATH"); return; }
        string version = GameVersion();

        // Isolated HOME: without a name and without an imported config there is no download attempt at all.
        string? savedHome = Opt("HOME"), savedSecret = Opt("RWH_STEAM_CONFIG_BASE64"), savedFile = Opt("RWH_STEAM_CONFIG_FILE");
        string home = At("external-home");
        Directory.CreateDirectory(home);
        var temps = Directory.GetDirectories(Path.GetTempPath(), "rwh-steam-*");
        try
        {
            Environment.SetEnvironmentVariable("HOME", home);
            Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64", null);
            Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_FILE", null);
            Fail("STEAM_AUTH_REQUIRED", "init", "--source", "steamcmd", "--steamcmd-path", steamcmd);
            Cli.Check(GameVersion() == version, "refused authorization keeps the working installation");
            // The real tool refuses a name that has no saved session; RWH reports the reason and the way in.
            string marker = "rwhmarker" + Guid.NewGuid().ToString("N");
            JsonObject stale = Fail("STEAM_AUTH_REQUIRED", "init", "--source", "steamcmd", "--steamcmd-path", steamcmd, "--steam-username", marker);
            Cli.Check(((string?)stale["message"])!.Contains("no saved session", StringComparison.Ordinal) && ((string?)stale["message"])!.Contains("steamcmd +login", StringComparison.Ordinal),
                $"a real refusal names the reason and the sign-in command: {stale}");
            NoSecret(marker);

            // Import settings: Windows refuses BASE64; both sources and an unreadable file are INVALID_CONFIG everywhere.
            string missingFile = At("no-such-config.vdf");
            Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64", "bm90IGEgc2Vzc2lvbg==");
            if (OperatingSystem.IsWindows()) Fail("INVALID_CONFIG", "init", "--source", "steamcmd", "--steamcmd-path", steamcmd);
            Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_FILE", missingFile);
            Fail("INVALID_CONFIG", "init", "--source", "steamcmd", "--steamcmd-path", steamcmd);
            Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64", null);
            Fail("INVALID_CONFIG", "init", "--source", "steamcmd", "--steamcmd-path", steamcmd, "--steam-username", marker);
            Cli.Check(GameVersion() == version && !Directory.Exists(At(".rwh/game/Incoming")), "refused import settings attempt no download");
            Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_FILE", null);

            // Imported test config with a marker account: SteamCMD rejects it, RWH never persists or prints it.
            string account = "rwhmarker" + Guid.NewGuid().ToString("N");
            string config = "\"InstallConfigStore\"\n{\n\t\"Software\"\n\t{\n\t\t\"Valve\"\n\t\t{\n\t\t\t\"Steam\"\n\t\t\t{\n" +
                $"\t\t\t\t\"Accounts\"\n\t\t\t\t{{\n\t\t\t\t\t\"{account}\"\n\t\t\t\t\t{{\n\t\t\t\t\t}}\n\t\t\t\t}}\n" +
                $"\t\t\t\t\"ConnectCache\"\n\t\t\t\t{{\n\t\t\t\t\t\"{account}\"\n\t\t\t\t\t\"0\"\n\t\t\t\t}}\n\t\t\t}}\n\t\t}}\n\t}}\n}}\n";
            string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(config));
            string markerFile = At("external-config.vdf");
            File.WriteAllBytes(markerFile, Encoding.UTF8.GetBytes(config));
            // FILE on every OS, then BASE64 where a Windows environment value could not carry it.
            foreach (bool fromFile in OperatingSystem.IsWindows() ? new[] { true } : new[] { true, false })
            {
                // A session directory left by a killed Run is removed on the next import; one of a live Run stays.
                string orphan = Path.Combine(Path.GetTempPath(), "rwh-steam-" + Guid.NewGuid().ToString("N"));
                string live = Path.Combine(Path.GetTempPath(), "rwh-steam-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(orphan); Directory.CreateDirectory(live);
                File.WriteAllBytes(Path.Combine(orphan, "lock"), []);
                using var liveLock = new FileStream(Path.Combine(live, "lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
                if (fromFile) Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_FILE", markerFile);
                else Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64", encoded);
                Fail("STEAM_AUTH_REQUIRED", "init", "--source", "steamcmd", "--steamcmd-path", steamcmd);
                NoSecret(encoded, config, account, markerFile);
                Cli.Check(!Directory.Exists(orphan) && Directory.Exists(live),
                    "orphaned session directory is removed, a locked one is kept");
                liveLock.Dispose();
                File.Delete(Path.Combine(live, "lock"));
                Directory.Delete(live);
                Cli.Check(!Directory.GetDirectories(Path.GetTempPath(), "rwh-steam-*").Except(temps).Any(),
                    "temporary SteamCMD home is removed");
                Cli.Check(GameVersion() == version && JsonNode.Parse(Text(".rwh/state/source.json"))?["kind"]?.GetValue<string>() != "steamcmd",
                    "refused authorization keeps the previous source and installation");
                Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_FILE", null);
                Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64", null);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", savedHome);
            Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64", savedSecret);
            Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_FILE", savedFile);
        }

        string? username = Opt("RWH_CHECKS_STEAM_USERNAME");
        if (Opt("RWH_CHECKS_STEAM") != "1" || username == null)
        {
            Skip("set RWH_CHECKS_STEAM=1 and RWH_CHECKS_STEAM_USERNAME=<account name> with an authorized SteamCMD session, or RWH_STEAM_CONFIG_FILE (Unix: or RWH_STEAM_CONFIG_BASE64), to download RimWorld");
            return;
        }
        // Authorized download of the full game into the stand.
        JsonObject init = Call("init", "--source", "steamcmd", "--steam-username", username);
        Cli.Check(!Directory.Exists(At(".rwh/game/RimWorld/steamapps")), "SteamCMD cache is absent from the installed game");
        string downloaded = GameVersion();
        Cli.Check((string?)init["source"] == "steamcmd" && Version.TryParse(downloaded, out var v) && v >= new Version(1, 7) &&
            (string?)JsonNode.Parse(Text(".rwh/state/source.json"))!["kind"] == "steamcmd" && !Directory.Exists(At(".rwh/game/Incoming")),
            $"SteamCMD installation {downloaded}: {init}");
        JsonObject again = Call("init", "--steam-username", username);
        Cli.Check((string?)again["source"] == "steamcmd" && again["changed"] is JsonArray { Count: 0 } && GameVersion() == downloaded,
            $"saved SteamCMD source is reused without --source: {again}");
        Cli.Check(!Directory.Exists(At(".rwh/game/RimWorld/steamapps")), "refresh also excludes Workshop subscriptions");
        NoSecret(Opt("RWH_STEAM_CONFIG_BASE64"), Opt("RWH_STEAM_CONFIG_FILE"));
        Console.WriteLine($"PASS steam {downloaded}");
    }
}
