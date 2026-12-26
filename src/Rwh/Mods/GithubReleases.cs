// parents: @.frostline/graph/m-github-source.xml
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Rwh.Protocol;

namespace Rwh.Mods;

internal sealed class GithubReleases(string stage, Action<string> log)
{
    const long DownloadLimit = 2L << 30;
    const long ExpandedLimit = 16L << 30;
    const int EntryLimit = 250_000;

    internal static readonly HttpClient Client = new()
    {
        DefaultRequestHeaders = { { "User-Agent", $"RimWorldHarness/{Wire.Version}" } }
    };
    readonly Dictionary<string, JsonElement> releases = [];
    readonly Dictionary<string, Archive> downloaded = [];

    static async Task<JsonElement> Release(string repo, string selector, CancellationToken ct)
    {
        using var response = await Client.GetAsync($"https://api.github.com/repos/{repo}/releases/{selector}", ct);
        response.EnsureSuccessStatusCode();
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return json.RootElement.Clone();
    }

    public static async Task<string> Latest(string repo, CancellationToken ct) =>
        (await Release(repo, "latest", ct)).GetProperty("tag_name").GetString()!;

    public async Task<Archive> Fetch(ModSpec spec, CancellationToken ct)
    {
        string key = $"{spec.Github}@{spec.Version}";
        try
        {
            if (!releases.TryGetValue(key, out var release))
                releases[key] = release = await Release(spec.Github!, $"tags/{Uri.EscapeDataString(spec.Version!)}", ct);
            if (release.GetProperty("tag_name").GetString() != spec.Version)
                throw new Failure("SOURCE_UNAVAILABLE", $"GitHub did not resolve exact tag {key}.");
            var assets = release.GetProperty("assets").EnumerateArray()
                .Where(a => IsArchive(a.GetProperty("name").GetString()!))
                .ToDictionary(a => a.GetProperty("name").GetString()!);
            var name = spec.Asset ?? (assets.Count == 1 ? assets.Keys.Single() : null);
            string list = assets.Count == 0 ? "(none)" : string.Join(", ", assets.Keys);
            if (spec.Asset == null && assets.Count > 1)
                throw new Failure("ASSET_AMBIGUOUS", $"Choose an explicit asset for {key}. Archives: {list}");
            if (name == null || !assets.TryGetValue(name, out var asset))
                throw new Failure("ASSET_NOT_FOUND", $"Missing supported asset '{name}' for {key}. Archives: {list}");

            string url = asset.GetProperty("browser_download_url").GetString()!;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException("Expected an HTTPS release asset URL");
            string? digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
            string? expected = spec.Sha256 ??
                ((digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ?? false) ? digest[7..] : null);
            if (!downloaded.TryGetValue(url, out var archive))
            {
                log($"Downloading GitHub release {key} ({name})");
                Directory.CreateDirectory(stage);
                string root = Path.Combine(stage, Guid.NewGuid().ToString("N"));
                string path = root + ".archive";
                await using var source = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
                    FileShare.None, 8192, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
                byte[] buffer = new byte[81920];
                using (var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    response.EnsureSuccessStatusCode();
                    if (response.Content.Headers.ContentLength > DownloadLimit)
                        throw new InvalidDataException("GitHub asset exceeds 2 GiB");
                    await using var input = await response.Content.ReadAsStreamAsync(ct);
                    await Copy(input, source, buffer, DownloadLimit, "GitHub asset exceeds 2 GiB", ct);
                }
                source.Position = 0;
                string hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(source, ct));
                Check(hash);
                source.Position = 0;
                Directory.CreateDirectory(root);
                await Extract(source, buffer, root, name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase), ct);
                downloaded[url] = archive = new Archive(root, name, hash);
            }
            Check(archive.Hash);
            return archive;

            void Check(string hash)
            {
                if (expected != null && !hash.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new Failure("CHECKSUM_MISMATCH", $"Wrong SHA-256 for {key}/{name}. Received {hash}.");
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested &&
            e is HttpRequestException or OperationCanceledException or InvalidDataException or JsonException or KeyNotFoundException)
        {
            throw new Failure("SOURCE_UNAVAILABLE", $"GitHub release {key}: {e.Message}");
        }
    }

    static bool IsArchive(string name) =>
        name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase);

    static async Task<long> Copy(Stream input, Stream output, byte[] buffer, long remaining, string error, CancellationToken ct)
    {
        while (true)
        {
            int n = await input.ReadAsync(buffer, ct);
            if (n == 0) return remaining;
            if (n > remaining) throw new InvalidDataException(error);
            await output.WriteAsync(buffer.AsMemory(0,n), ct);
            remaining -= n;
        }
    }

    static async Task Extract(Stream source, byte[] buffer, string root, bool zip, CancellationToken ct)
    {
        long remaining = ExpandedLimit;
        int entries = 0;
        // Only plain files and directories. Never create or follow archive links.
        async Task Write(string name, Stream? content, int mode)
        {
            ct.ThrowIfCancellationRequested();
            if (++entries > EntryLimit) throw new InvalidDataException($"Archive exceeds {EntryLimit} entries");
            name = name.Replace('\\', '/');
            if (name.StartsWith('/') || name.Contains(':') || name.Split('/').Contains(".."))
                throw new InvalidDataException($"Invalid archive path: {name}");
            var path = Path.Combine(root, name);
            if (content == null) Directory.CreateDirectory(path);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                    remaining = await Copy(content, file, buffer, remaining, "Expanded archive exceeds 16 GiB", ct);
                if (!OperatingSystem.IsWindows() && (mode & 0x1FF) != 0)
                    File.SetUnixFileMode(path, (UnixFileMode)(mode & 0x1FF));
            }
        }

        if (zip)
        {
            using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
            if (archive.Entries.Count > EntryLimit) throw new InvalidDataException($"Archive exceeds {EntryLimit} entries");
            foreach (var entry in archive.Entries)
            {
                if (entry.Length > remaining) throw new InvalidDataException("Expanded archive exceeds 16 GiB");
                int mode = entry.ExternalAttributes >> 16;
                if ((mode & 0xF000) is not (0 or 0x4000 or 0x8000))
                    throw new InvalidDataException($"Unsupported archive entry: {entry.FullName}");
                await using var stream = entry.FullName.EndsWith('/') ? null : entry.Open();
                await Write(entry.FullName, stream, mode);
            }
        }
        else
        {
            using var compressed = new GZipStream(source, CompressionMode.Decompress, true);
            using var archive = new TarReader(compressed);
            while (await archive.GetNextEntryAsync(cancellationToken: ct) is { } entry)
            {
                if (entry.Length > remaining) throw new InvalidDataException("Expanded archive exceeds 16 GiB");
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.Directory))
                    throw new InvalidDataException($"Unsupported archive entry: {entry.Name}");
                await Write(entry.Name, entry.EntryType == TarEntryType.Directory ? null : entry.DataStream ?? Stream.Null,
                    (int)entry.Mode);
            }
        }
    }

    internal sealed record Archive(string Root, string Asset, string Hash)
    {
        public string Find(string id)
        {
            string? match = null;
            foreach (var path in Directory.EnumerateFiles(Root, "About.xml", SearchOption.AllDirectories))
            {
                var about = Directory.GetParent(path)!;
                if (about.Name != "About") continue;
                XElement data;
                try { data = XElement.Load(path); }
                catch (XmlException) { continue; }
                if (!id.Equals(data.Element("packageId")?.Value.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (match != null)
                    throw new Failure("ASSET_AMBIGUOUS", $"Multiple copies of {id} in {Asset}.");
                match = about.Parent!.FullName;
            }
            return match ?? throw new Failure("PACKAGE_ID_MISMATCH", $"No About/About.xml for {id} in {Asset}.");
        }
    }
}
