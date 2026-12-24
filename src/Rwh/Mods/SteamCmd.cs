// parents: @.frostline/graph/m-steamcmd.xml
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using static Rwh.Mods.LocalSource;

namespace Rwh.Mods;

public static partial class ModManager
{
    public static Task InstallGame(string destination, string branch, string? steamcmd, Action<string> log,
        CancellationToken ct) =>
        SteamCmd.Run(destination, branch, null, steamcmd, log, ct);
}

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
        catch (FormatException) { throw Auth(); }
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

    static Failure Auth() => new("STEAM_AUTH_REQUIRED",
        "Sign in to SteamCMD separately with a licensed account and refresh its saved session.");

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

    // SteamCMD requires the account name even with a saved session.
    // Never echo config values, arguments or raw login diagnostics.
    static string? Account(string vdf)
    {
        var match = Regex.Match(vdf, """
            "Accounts"\s*\{\s*"([a-zA-Z0-9_.-]+)"\s*\{
            """, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value : null;
    }

    static string? NativeAccount(string executable)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] dirs = OperatingSystem.IsWindows() ? [Path.GetDirectoryName(executable)!] :
            [Path.Combine(home, "Steam"), Path.Combine(home, ".steam", "steam"), Path.Combine(home, ".steam"),
             Path.Combine(home, "Library", "Application Support", "Steam"), Path.GetDirectoryName(executable)!];
        foreach (string dir in dirs)
        {
            var path = Path.Combine(dir, "config", "config.vdf");
            if (!File.Exists(path)) continue;
            string vdf = File.ReadAllText(path);
            if (vdf.Contains("\"ConnectCache\"", StringComparison.OrdinalIgnoreCase) && Account(vdf) is string account)
                return account;
        }
        return null;
    }

    public static async Task Run(string destination, string? branch, long? workshop, string? steamcmd,
        Action<string> log, CancellationToken ct)
    {
        string executable = Executable(steamcmd);
        byte[]? config = Import();
        DirectoryInfo? home = null;
        FileStream? session = null;
        try
        {
            string? account;
            if (config != null)
            {
                account = Account(Encoding.UTF8.GetString(config)) ?? throw Auth();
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
            else account = NativeAccount(executable) ?? (workshop != null ? "anonymous" : throw Auth());

            log(workshop == null ? "Downloading RimWorld via SteamCMD" : $"Downloading Workshop item {workshop}");
            Directory.CreateDirectory(destination);
            List<string> args = ["+@ShutdownOnFailedCommand", "1", "+@NoPromptForPassword", "1",
                "+force_install_dir", Path.GetFullPath(destination), "+login", account];
            if (workshop != null) args.AddRange(["+workshop_download_item", App, workshop.Value.ToString()]);
            else
            {
                if (branch == null || branch.Length == 0 || branch.StartsWith('+') || branch.Contains('\n'))
                    throw new Failure("INVALID_CONFIG", "Invalid Steam branch.");
                args.AddRange(["+app_update", App, "-beta", branch]);
            }
            args.AddRange(["validate", "+quit"]);
            int code = await Invoke(executable, home, args, ct);
            if (code != 0)
                throw new Failure("SOURCE_UNAVAILABLE", $"SteamCMD failed (exit {code}). Check the SteamCMD session and network.");
        }
        finally { session?.Dispose(); if (home != null) Remove(home.FullName); }
    }

    // Exit code 0 means the command succeeded; never echoes raw SteamCMD diagnostics.
    static async Task<int> Invoke(string executable, DirectoryInfo? home, List<string> args, CancellationToken ct)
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
        bool auth = false, success = false;
        async Task Drain(StreamReader reader)
        {
            while (await reader.ReadLineAsync() is string line)
            {
                if (line.Contains("Success!", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("Downloaded item", StringComparison.OrdinalIgnoreCase)) success = true;
                if (line.Contains("Password:", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("Invalid Password", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("Steam Guard", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("Not logged on", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("No subscription", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("No license", StringComparison.OrdinalIgnoreCase) ||
                    // @NoPromptForPassword turns a login without a saved session into this failure (exit 5).
                    line.Contains("No cached credentials", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("Cached credentials not found", StringComparison.OrdinalIgnoreCase)) auth = true;
            }
        }
        await Task.WhenAll(process.WaitForExitAsync(), Drain(process.StandardOutput), Drain(process.StandardError));
        ct.ThrowIfCancellationRequested();
        if (process.ExitCode == 0 && (args.Count == 1 || success)) return 0;
        if (auth) throw Auth();
        // Exit 7 after a success line: the bootstrapper restarted and the relaunched SteamCMD completed the command.
        return success && process.ExitCode == 7 ? 0 : process.ExitCode;
    }
}
