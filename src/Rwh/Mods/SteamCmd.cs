// parents: @.frostline/graph/m-steamcmd.xml
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using static Rwh.SafePath;

namespace Rwh.Mods;

internal static class SteamCmd
{
    const string Secret = "RWH_STEAM_CONFIG_BASE64", SecretFile = "RWH_STEAM_CONFIG_FILE";
    const string App = "294100";
    const string Session = "rwh-steam-", Lock = "lock";

    // Variables that carry the imported session; never passed to SteamCMD, hooks or the game.
    internal static readonly string[] Secrets = [Secret, SecretFile];

    static Failure Invalid(string message) => new("INVALID_CONFIG", message);

    // Imported config.vdf bytes, or null for a native session. Never echoes the path, value or content.
    static byte[]? Import()
    {
        string? encoded = Environment.GetEnvironmentVariable(Secret), file = Environment.GetEnvironmentVariable(SecretFile);
        // A Windows environment value is limited to 32767 characters, below a real config.vdf.
        if (OperatingSystem.IsWindows() && encoded != null)
            throw Invalid($"{Secret} is not supported on Windows; set {SecretFile} to the path of config.vdf.");
        if (encoded != null && file != null)
            throw Invalid($"Set only one of {SecretFile} and {Secret}.");
        if (file != null)
        {
            try { return File.ReadAllBytes(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            { throw Invalid($"{SecretFile} must point to a readable config.vdf."); }
        }
        if (encoded == null) return null;
        try { return Convert.FromBase64String(encoded); }
        catch (FormatException) { throw Auth("RWH_STEAM_CONFIG_BASE64 is not valid Base64"); }
    }

    public static string Executable(string? argument)
    {
        string? explicitPath = argument ?? Environment.GetEnvironmentVariable("RWH_STEAMCMD_PATH");
        string name = OperatingSystem.IsWindows() ? "steamcmd.exe" : "steamcmd";
        IEnumerable<string> candidates = explicitPath != null ? [explicitPath] :
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(dir => dir.Length > 0).Select(dir => Path.Combine(dir, name));
        foreach (string path in candidates)
            if (File.Exists(path) && (OperatingSystem.IsWindows() ||
                (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherExecute)) != 0))
                return Path.GetFullPath(path);
        throw new Failure("DEPENDENCY_MISSING", $"SteamCMD executable not found: {explicitPath ?? name}.");
    }

    // The account name is not a secret; it is all SteamCMD needs to reuse its own saved session.
    // It comes only from the user: never from a Steam or SteamCMD configuration file.
    internal static string? Account(string? argument)
    {
        string? name = argument ?? Environment.GetEnvironmentVariable("RWH_STEAM_USERNAME");
        if (name != null && !Regex.IsMatch(name, @"\A[A-Za-z0-9_.-]+\z"))
            throw Invalid("Expected a Steam account name (letters, digits, '_', '.', '-').");
        return name;
    }

    static Failure Auth(string reason) => new("STEAM_AUTH_REQUIRED",
        $"SteamCMD did not accept the login: {reason}. Run `steamcmd +login <account name>` once on this machine and pass " +
        "the name with --steam-username or RWH_STEAM_USERNAME, or point RWH_STEAM_CONFIG_FILE at a config.vdf.");

    // The session directory carries the imported config.vdf and is removed when Run ends. A process
    // killed meanwhile leaves it behind: its lock file is held open with FileShare.None for the whole
    // Run, so a lock that can be opened belongs to nobody. Directories of live Runs stay untouched.
    static void RemoveOrphanSessions()
    {
        foreach (string dir in Directory.EnumerateDirectories(Path.GetTempPath(), Session + "*"))
        {
            try
            {
                using var probe = new FileStream(Path.Combine(dir, Lock), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            try { Remove(dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    // Never echo config values, arguments or raw login diagnostics.
    static string? ImportedAccount(string vdf)
    {
        var match = Regex.Match(vdf, """
            "Accounts"\s*\{\s*"([a-zA-Z0-9_.-]+)"\s*\{
            """, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value : null;
    }

    public static async Task Run(string destination, string? branch, long? workshop, string? steamcmd, string? username,
        Action<string> log, CancellationToken ct)
    {
        string executable = Executable(steamcmd);
        byte[]? config = Import();
        string? account = Account(username);
        DirectoryInfo? home = null;
        FileStream? session = null;
        try
        {
            if (config != null)
            {
                if (account != null) throw Invalid("Set only one of a Steam account name and an imported config.vdf.");
                account = ImportedAccount(Encoding.UTF8.GetString(config)) ?? throw Auth("the imported config.vdf names no account");
                RemoveOrphanSessions();
                home = Directory.CreateTempSubdirectory(Session);
                session = new FileStream(Path.Combine(home.FullName, Lock), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                if (OperatingSystem.IsWindows())
                {
                    // SteamCMD on Windows uses a config relative to the executable.
                    string copy = Path.Combine(home.FullName, "steamcmd.exe");
                    File.Copy(executable, copy);
                    executable = copy;
                }
                // A fresh copy extracts and updates itself, relaunches and exits 7 (the bootstrapper's restart).
                // Repeat to reach the relaunched installation; it reports the real result.
                int exit;
                for (int attempt = 0; (exit = await Invoke(executable, home, ["+quit"], ct)) != 0 && attempt < 2; attempt++) { }
                if (exit != 0) throw new Failure("SOURCE_UNAVAILABLE", $"SteamCMD failed (exit {exit}). Check the SteamCMD session and network.");
                string steam = OperatingSystem.IsWindows() ? home.FullName :
                    OperatingSystem.IsMacOS() ? Path.Combine(home.FullName, "Library", "Application Support", "Steam") :
                    Directory.Exists(Path.Combine(home.FullName, ".steam", "steam"))
                        ? Path.Combine(home.FullName, ".steam", "steam") : Path.Combine(home.FullName, "Steam");
                string dir = Path.Combine(steam, "config");
                Directory.CreateDirectory(dir);
                await File.WriteAllBytesAsync(Path.Combine(dir, "config.vdf"), config, ct);
            }
            else if (account == null)
            {
                if (workshop == null) throw Auth("no Steam account name was given for the game download");
                account = "anonymous";
            }

            log(workshop == null ? "Downloading RimWorld via SteamCMD" : $"Downloading Workshop item {workshop}");
            Directory.CreateDirectory(destination);
            string[] options = ["+@ShutdownOnFailedCommand", "1", "+@NoPromptForPassword", "1"];
            if (workshop != null)
            {
                await RunChecked([.. options, "+force_install_dir", Path.GetFullPath(destination), "+login", account,
                    "+workshop_download_item", App, workshop.Value.ToString(), "validate", "+quit"]);
                return;
            }

            if (branch == null || !ManifestValidation.Branch(branch)) throw Invalid("Invalid Steam branch.");
            await SteamDepots.Install(App, branch, Path.GetFullPath(destination), Query, log);

            async Task<string> Query(List<string> commands)
            {
                var output = new StringBuilder();
                await RunChecked([.. options, "+login", account, .. commands, "+quit"], output);
                return output.ToString();
            }

            async Task RunChecked(List<string> args, StringBuilder? output = null)
            {
                int code = await Invoke(executable, home, args, ct, output);
                if (code != 0)
                    throw new Failure("SOURCE_UNAVAILABLE", $"SteamCMD failed (exit {code}). Check the SteamCMD session and network.");
            }
        }
        finally { session?.Dispose(); if (home != null) Remove(home.FullName); }
    }

    // Exit code 0 means the command succeeded; never echoes raw SteamCMD diagnostics.
    static async Task<int> Invoke(string executable, DirectoryInfo? home, List<string> args, CancellationToken ct, StringBuilder? output = null)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        foreach (string secret in Secrets) start.Environment.Remove(secret);
        if (home != null)
        {
            start.Environment["HOME"] = home.FullName;
            start.Environment.Remove("XDG_CONFIG_HOME");
            start.Environment.Remove("XDG_DATA_HOME");
        }
        foreach (string arg in args) start.ArgumentList.Add(arg);
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new Failure("DEPENDENCY_MISSING", "SteamCMD failed to start.");
        process.StandardInput.Close();
        using var cancel = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        });
        bool auth = false, success = false, guard = false, subscription = false, credentials = false;
        string reason = "refused";
        async Task Drain(StreamReader reader)
        {
            while (await reader.ReadLineAsync() is string line)
            {
                if (output != null && reader == process.StandardOutput)
                    output.AppendLine(Regex.Replace(line, @"\x1b\[[0-9;]*m", ""));
                if (line.Contains("Success!", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("Downloaded item", StringComparison.OrdinalIgnoreCase)) success = true;
                if (line.Contains("Steam Guard", StringComparison.OrdinalIgnoreCase)) guard = true;
                if (line.Contains("No subscription", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("No license", StringComparison.OrdinalIgnoreCase)) subscription = true;
                if (line.Contains("Password:", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("Invalid Password", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("Not logged on", StringComparison.OrdinalIgnoreCase) ||
                    // @NoPromptForPassword turns a login without a saved session into this failure (exit 5).
                    line.Contains("No cached credentials", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("Cached credentials not found", StringComparison.OrdinalIgnoreCase)) credentials = true;
                if (guard || subscription || credentials) auth = true;
            }
        }
        await Task.WhenAll(process.WaitForExitAsync(), Drain(process.StandardOutput), Drain(process.StandardError));
        ct.ThrowIfCancellationRequested();
        if (process.ExitCode == 0 && (args.Count == 1 || success || (output != null && !auth))) return 0;
        if (credentials) reason = "no saved session for this account";
        else if (guard) reason = "Steam Guard";
        else if (subscription) reason = "this account has no subscription for the item";
        if (auth) throw Auth(reason);
        // Exit 7 after a success line: the bootstrapper restarted and the relaunched SteamCMD completed the command.
        return (success || output != null) && process.ExitCode == 7 ? 0 : process.ExitCode;
    }
}
