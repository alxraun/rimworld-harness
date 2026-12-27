// parents: @.frostline/graph/m-game-installation.xml, @.frostline/graph/m-steamcmd.xml, @.frostline/graph/m-workshop-source.xml, @.frostline/graph/m-commands.xml
using System.Text;

namespace Rwh.E2ETests;

// SteamCMD without the network: a POSIX stand-in records every call (the account name is
// masked to its length) and answers as the scenario directs through RWH_FAKE_MODE.
// The real tool is exercised by the network scenarios in External.cs.
public static class SteamCmdTests
{
    const string FakePackage = "author.fake";

    // Writes the stand-in and points the product at it through the environment.
    static string SteamStandIn(string mode)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) { Cli.Skip("the SteamCMD stand-in is a POSIX shell script"); return ""; }
        string bin = Stand.ScenarioAt("steamcmd-bin"), log = Stand.ScenarioAt("steamcmd-calls.log");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "steamcmd"), """
            #!/bin/sh
            # Stand-in SteamCMD. Records the call; RWH_FAKE_MODE selects the answer.
            log="$RWH_FAKE_LOG"; [ -n "$log" ] || exit 99
            prev=""; p2=""; dir=""; item=""
            {
              echo "--- call"
              for a in "$@"; do
                if [ "$prev" = "+login" ]; then
                  if [ "$a" = "anonymous" ]; then echo "  +login anonymous"; else echo "  +login <account:${#a}>"; fi
                elif [ "$a" != "+login" ]; then echo "  $a"; fi
                [ "$prev" = "+force_install_dir" ] && dir="$a"
                [ "$p2" = "+workshop_download_item" ] && item="$a"
                p2="$prev"; prev="$a"
              done
              env | cut -d= -f1 | grep -E '^(RWH_|HOME$)' | sort | sed 's/^/  env /'
            } >> "$log"
            case "$RWH_FAKE_MODE" in
              game|partial|unknown|unlicensed)
                while [ "$#" -gt 0 ]; do
                  case "$1" in
                    +app_update|+workshop_download_item) exit 98 ;;
                    +app_info_print)
                      cat <<'VDF'
            "294100"
            {
              "depots"
              {
                "workshopdepot" "294100"
                "101" { "config" { "oslist" "linux,macos" "osarch" "64" }
                        "manifests" { "public" { "gid" "1000" } "beta" { "gid" "1001" } "base-only" { "gid" "1009" } } }
                "102" { "config" { "oslist" "windows" } "manifests" { "beta" { "gid" "1002" } } }
                "103" { "config" { "oscpu" "arm64" "oslist" "linux" } "manifests" { "beta" { "gid" "1003" } } }
                "104" { "config" { "osarch" "32" } "manifests" { "beta" { "gid" "1004" } } }
                "105" { "dlcappid" "501" "manifests" { "beta" { "gid" "18446744073709551614" } } }
                "106" { "dlcappid" "502" "manifests" { "beta" { "gid" "1006" } } }
                "107" { "dlcappid" "503" }
                "108" { "dlcappid" "504" "manifests" { "public" { "gid" "1008" } } }
              }
            }
            VDF
                      ;;
                    +licenses_for_app)
                      case "$2" in
                        501) echo " - Apps : 500, 501, (2 in total)" ;;
                        502) [ "$RWH_FAKE_MODE" = unknown ] || echo "No active license found for appID 502." ;;
                        *) exit 98 ;;
                      esac ;;
                    +download_depot)
                      [ "$2" = 294100 ] && [ "$5" = 0 ] && [ -n "$6" ] || exit 99
                      case "$3/$4" in
                        101/1001|101/1009)
                                  if [ "$RWH_FAKE_MODE" = unlicensed ]; then
                                    echo "ERROR! Depot download failed (No subscription)."
                                    exit 8
                                  fi
                                  echo state > "$6/../state_294100_101.patch" || exit 99
                                  cp -R "$RWH_FAKE_GAME/." "$6/" || exit 99
                                  mkdir -p "$6/steamapps/workshop/content/294100/123" || exit 99 ;;
                        105/18446744073709551614)
                          [ "$RWH_FAKE_MODE" = partial ] && exit 0
                          echo installed > "$6/dlc-marker" || exit 99 ;;
                        *) exit 98 ;;
                      esac
                      echo "Depot download complete : $6 (manifest $4)" ;;
                  esac
                  shift
                done
                exit 0 ;;
              ok|exit7)
                mod="$dir/steamapps/workshop/content/294100/$item"
                mkdir -p "$mod/About"
                printf '<ModMetaData><name>Fake</name><author>Checks</author><packageId>%s</packageId><supportedVersions><li>1.7</li></supportedVersions></ModMetaData>\n' "$RWH_FAKE_PACKAGE" > "$mod/About/About.xml"
                echo "Success! Downloaded item $item to \"$mod\" (10 bytes)."
                [ "$RWH_FAKE_MODE" = exit7 ] && exit 7
                exit 0 ;;
              nocreds) echo "Logging in user x to Steam Public..."; echo "Failed to log on to Steam: No cached credentials."; exit 5 ;;
              nosub) echo "ERROR! Download item 294100 $item failed (No subscription)."; exit 8 ;;
              guard) echo "This account requires Steam Guard."; exit 5 ;;
              fail) echo "ERROR! Disk write failed."; exit 42 ;;
            esac
            exit 98
            """);
        File.SetUnixFileMode(Path.Combine(bin, "steamcmd"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(log, "");
        Environment.SetEnvironmentVariable("RWH_STEAMCMD_PATH", Path.Combine(bin, "steamcmd"));
        Environment.SetEnvironmentVariable("RWH_FAKE_LOG", log);
        Environment.SetEnvironmentVariable("RWH_FAKE_MODE", mode);
        return log;
    }

    static string SteamManifest(string package, long item = 123456) =>
        $"profiles:\n  default: []\nmods:\n  {package}:\n    workshop: {item}\n";

    static string[] SteamCalls(string log) => File.ReadAllText(log).Split("--- call", StringSplitOptions.RemoveEmptyEntries).Select(c => c.Trim()).ToArray();

    static void SteamReset(string log, string package, string mode)
    {
        File.WriteAllText(log, "");
        Environment.SetEnvironmentVariable("RWH_FAKE_PACKAGE", package);
        Environment.SetEnvironmentVariable("RWH_FAKE_MODE", mode);
        Stand.Manifest(SteamManifest(package));
    }

    static async Task SteamDownload(string package, string mode, params string[] options)
    {
        SteamReset(Stand.ScenarioAt("steamcmd-calls.log"), package, mode);
        await Cli.Call(["init", .. options]);
    }

    static void NoSteamSecrets(string[] calls, string description)
    {
        string env = string.Join('\n', calls.SelectMany(c => c.Split('\n').Where(l => l.Contains("  env "))));
        Cli.Check(env.Length > 0 && !env.Contains("RWH_STEAM_CONFIG_FILE") && !env.Contains("RWH_STEAM_CONFIG_BASE64"),
            description, "no RWH_STEAM_CONFIG_* in the SteamCMD environment", env);
    }

    // scenario: steamcmd/game
    // summary: native branch depots, licensed DLC, Workshop exclusion and rollback on incomplete replies
    // requires: cli
    // verifies: m-game-installation.copy, m-game-installation.rollback, m-game-installation.source, m-steamcmd.session
    public static async Task SteamGame()
    {
        string log = SteamStandIn("game");
        if (log == "") return;
        Stand.Manifest("game:\n  branch: beta\n  dlc: []\nprofiles:\n  default: []\n");
        Environment.SetEnvironmentVariable("RWH_FAKE_GAME", Cli.Install);
        Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_FILE", null);
        Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64", null);
        await Cli.Call("init", "--source", "steamcmd", "--steam-username", "alice");
        Cli.Check(Stand.Exists(".rwh/game/RimWorld/Version.txt") && !Directory.Exists(Stand.At(".rwh/game/RimWorld/steamapps")),
            "SteamCMD publishes the game without its Workshop cache");
        Cli.Check(!Stand.Exists(".rwh/game/state_294100_101.patch") && !Directory.Exists(Stand.At(".rwh/game/Incoming")),
            "SteamCMD patch files stay inside staging and are discarded");
        Cli.Check(Stand.Exists(".rwh/game/RimWorld/dlc-marker"), "licensed DLC downloads even with an empty activation list");
        Cli.Check(!File.ReadAllText(log).Contains("+app_update"), "the game download avoids Workshop synchronization");
        Stand.Write(".rwh/game/RimWorld/Mods/keep", "managed");
        var refresh = await Cli.Call("init", "--steam-username", "alice");
        Cli.Check(refresh["changed"] is System.Text.Json.Nodes.JsonArray { Count: 0 } &&
            Stand.Text(".rwh/game/RimWorld/Mods/keep") == "managed", "depot refresh preserves working Mods and the source choice");
        Stand.Write(".rwh/game/RimWorld/previous", "preserve");
        foreach (var mode in new[] { "partial", "unknown", "unlicensed" })
        {
            Environment.SetEnvironmentVariable("RWH_FAKE_MODE", mode);
            await Cli.Fail(mode == "unlicensed" ? "STEAM_AUTH_REQUIRED" : "SOURCE_UNAVAILABLE", "init", "--steam-username", "alice");
            Cli.Check(Stand.Exists(".rwh/game/RimWorld/previous") && !Directory.Exists(Stand.At(".rwh/game/Incoming")),
                $"a {mode} response preserves the old game and removes staging");
        }
        Environment.SetEnvironmentVariable("RWH_FAKE_MODE", "game");
        File.WriteAllText(log, "");
        Stand.Manifest("game:\n  branch: base-only\nprofiles:\n  default: []\n");
        await Cli.Call("init", "--steam-username", "alice");
        var calls = SteamCalls(log);
        Cli.Check(calls.Length == 2 && calls[0].Contains("+app_info_print") && calls[1].Contains("+download_depot") &&
            calls.All(c => !c.Contains("+licenses_for_app")), "without matching DLC only metadata and download calls are needed");
        Stand.Manifest("game:\n  branch: missing\nprofiles:\n  default: []\n");
        await Cli.Fail("SOURCE_UNAVAILABLE", "init", "--steam-username", "alice");
    }

    // ------------------------------------------------------------------ anonymous Workshop
    // scenario: steamcmd/anonymous
    // summary: a Workshop item downloads with +login anonymous when no account is named; a healthy entry is reused without a call
    // requires: cli
    // verifies: m-steamcmd.anonymous, m-steamcmd.session, m-steamcmd.executable, m-workshop-source.installation
    public static async Task SteamAnonymous()
    {
        await Cli.InitStand();
        string log = SteamStandIn("ok");
        if (log == "") return;
        await SteamDownload(FakePackage, "ok");
        var calls = SteamCalls(log);
        Cli.Equal(1, calls.Length.ToString(), "one SteamCMD call downloads the item");
        Cli.Check(calls[0].Contains("  +login anonymous\n") && calls[0].Contains("  +workshop_download_item\n  294100\n  123456\n"),
            "the login is anonymous and the item is requested for app 294100", calls[0]);
        NoSteamSecrets(calls, "no credential variables reach SteamCMD");
        Cli.Check(Stand.Exists($".rwh/mods/{FakePackage}/About/About.xml"), "the item is stored as a prepared dependency");
        int before = calls.Length;
        await Cli.Call("init");
        Cli.Equal(before.ToString(), SteamCalls(log).Length.ToString(), "a healthy prepared entry is reused without SteamCMD");
    }

    // ------------------------------------------------------------------ named account
    // scenario: steamcmd/username
    // summary: --steam-username beats RWH_STEAM_USERNAME; the name goes to +login; both a name and an imported config are INVALID_CONFIG
    // requires: cli
    // verifies: m-steamcmd.session, m-steamcmd.executable, m-commands.init
    public static async Task SteamUsername()
    {
        await Cli.InitStand();
        string log = SteamStandIn("ok");
        if (log == "") return;
        string? savedName = Environment.GetEnvironmentVariable("RWH_STEAM_USERNAME"), savedFile = Environment.GetEnvironmentVariable("RWH_STEAM_CONFIG_FILE"), savedSecret = Environment.GetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64");
        Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_FILE", null); Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64", null);
        try
        {
            await SteamDownload("author.a", "ok", "--steam-username", "alice");
            Cli.Check(SteamCalls(log)[0].Contains("  +login <account:5>\n") && !SteamCalls(log)[0].Contains("anonymous"),
                "--steam-username is passed to +login and anonymous is not used", SteamCalls(log)[0]);
            NoSteamSecrets(SteamCalls(log), "the account name is the only login input");
            Environment.SetEnvironmentVariable("RWH_STEAM_USERNAME", "bob");
            await SteamDownload("author.b", "ok", "--steam-username", "carol");
            Cli.Check(SteamCalls(log)[0].Contains("  +login <account:5>\n"), "an explicit name wins over RWH_STEAM_USERNAME", SteamCalls(log)[0]);
            await SteamDownload("author.c", "ok");
            Cli.Check(SteamCalls(log)[0].Contains("  +login <account:3>\n"), "RWH_STEAM_USERNAME names the account", SteamCalls(log)[0]);
            await Cli.Fail("INVALID_ARGUMENT", "init", "--steam-username", "bad name");
            int before = SteamCalls(log).Length;
            await Cli.Fail("INVALID_ARGUMENT", "init", "--steam-username", "bad name");
            Cli.Equal(before.ToString(), SteamCalls(log).Length.ToString(), "an invalid name is refused before SteamCMD runs");
            SteamReset(log, "author.d", "ok");
            Environment.SetEnvironmentVariable("RWH_STEAM_USERNAME", "bad name");
            await Cli.Fail("INVALID_CONFIG", "init");
            Environment.SetEnvironmentVariable("RWH_STEAM_USERNAME", "bob");
            SteamReset(log, "author.e", "ok");
            string config = Stand.Write("imported.vdf", "\"InstallConfigStore\"\n{\n}\n");
            Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_FILE", Stand.At(config));
            var both = await Cli.Fail("INVALID_CONFIG", "init", "--steam-username", "alice");
            Cli.Check(((string?)both["message"])!.Contains("only one", StringComparison.OrdinalIgnoreCase), "a name and an imported config together are refused", both);
            Cli.Equal("0", SteamCalls(log).Length.ToString(), "no SteamCMD call for the refused combinations");
        }
        finally
        {
            Environment.SetEnvironmentVariable("RWH_STEAM_USERNAME", savedName); Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_FILE", savedFile);
            Environment.SetEnvironmentVariable("RWH_STEAM_CONFIG_BASE64", savedSecret);
        }
    }

    // ------------------------------------------------------------------ refusals name the reason and the way in
    // scenario: steamcmd/refusal
    // summary: game download needs a name before any call; refused logins give STEAM_AUTH_REQUIRED with reason and action; exit 7 after success succeeds
    // requires: cli
    // verifies: m-steamcmd.session, m-steamcmd.anonymous, m-workshop-source.installation
    public static async Task SteamRefusal()
    {
        await Cli.InitStand();
        string log = SteamStandIn("nocreds");
        if (log == "") return;
        var game = await Cli.Fail("STEAM_AUTH_REQUIRED", "init", "--source", "steamcmd");
        Cli.Check(((string?)game["message"])!.Contains("--steam-username") && ((string?)game["message"])!.Contains("game", StringComparison.OrdinalIgnoreCase),
            "the game download without a name is refused with the way to name an account", game);
        Cli.Equal("0", SteamCalls(log).Length.ToString(), "no SteamCMD call without a name for the game");
        var stale = await Cli.Fail("STEAM_AUTH_REQUIRED", "init", "--source", "steamcmd", "--steam-username", "alice");
        Cli.Check(((string?)stale["message"])!.Contains("no saved session for this account") && ((string?)stale["message"])!.Contains("steamcmd +login"),
            "a login without a saved session names the reason and the sign-in command", stale);
        Cli.Check(!stale.ToJsonString().Contains("alice"), "the account name is not echoed", stale);

        SteamReset(log, "author.nosub", "nosub");
        var nosub = await Cli.Fail("STEAM_AUTH_REQUIRED", "init");
        Cli.Check(((string?)nosub["message"])!.Contains("no subscription", StringComparison.OrdinalIgnoreCase), "an anonymous refusal names the subscription", nosub);
        SteamReset(log, "author.guard", "guard");
        var guard = await Cli.Fail("STEAM_AUTH_REQUIRED", "init", "--steam-username", "alice");
        Cli.Check(((string?)guard["message"])!.Contains("Steam Guard", StringComparison.Ordinal), "Steam Guard is named", guard);
        SteamReset(log, "author.broken", "fail");
        await Cli.Fail("SOURCE_UNAVAILABLE", "init");
        Cli.Check(!Stand.Exists(".rwh/mods/author.broken"), "a failed download publishes nothing");
        SteamReset(log, "author.seven", "exit7");
        await Cli.Call("init");
        Cli.Check(Stand.Exists(".rwh/mods/author.seven/About/About.xml"), "exit 7 after a success line is a successful download");
    }

    // ------------------------------------------------------------------ tool lookup
    // scenario: steamcmd/lookup
    // summary: --steamcmd-path, then RWH_STEAMCMD_PATH, then PATH; an invalid explicit setting is never replaced
    // requires: cli
    // verifies: m-steamcmd.executable
    public static async Task SteamLookup()
    {
        await Cli.InitStand();
        string log = SteamStandIn("ok");
        if (log == "") return;
        string missing = Stand.ScenarioAt("no-such-steamcmd");
        await Cli.Fail("DEPENDENCY_MISSING", "init", "--source", "steamcmd", "--steam-username", "alice", "--steamcmd-path", missing);
        string? savedPath = Environment.GetEnvironmentVariable("RWH_STEAMCMD_PATH"), savedPathEnv = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", Path.GetDirectoryName(savedPath)! + Path.PathSeparator + savedPathEnv);
        try
        {
            Environment.SetEnvironmentVariable("RWH_STEAMCMD_PATH", missing);
            await Cli.Fail("DEPENDENCY_MISSING", "init", "--source", "steamcmd", "--steam-username", "alice");
            Cli.Equal("0", SteamCalls(log).Length.ToString(), "an invalid explicit setting is not replaced by PATH");
            Environment.SetEnvironmentVariable("RWH_STEAMCMD_PATH", null);
            await SteamDownload("author.frompath", "ok");
            Cli.Equal("1", SteamCalls(log).Length.ToString(), "steamcmd is found in PATH");
        }
        finally { Environment.SetEnvironmentVariable("RWH_STEAMCMD_PATH", savedPath); Environment.SetEnvironmentVariable("PATH", savedPathEnv); }
    }

    // ------------------------------------------------------------------ explicit consent
    // scenario: steamcmd/consent
    // summary: a Steam configuration in the home directory is never read: the account in it is not used nor printed
    // requires: cli
    // verifies: p-rwh.explicit-consent, m-steamcmd.session, m-steamcmd.anonymous
    public static async Task SteamConsent()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) { Cli.Skip("the home directory is redirected through HOME on Unix"); return; }
        await Cli.InitStand();
        string log = SteamStandIn("ok");
        if (log == "") return;
        string marker = "leakmarker" + Guid.NewGuid().ToString("N")[..8];
        string home = Stand.ScenarioAt("fake-home");
        foreach (string dir in new[] { ".steam/steam", "Steam", ".steam" })
            Stand.WriteScenario($"fake-home/{dir}/config/config.vdf",
                "\"InstallConfigStore\"\n{\n\t\"Software\"\n\t{\n\t\t\"Valve\"\n\t\t{\n\t\t\t\"Steam\"\n\t\t\t{\n" +
                $"\t\t\t\t\"Accounts\"\n\t\t\t\t{{\n\t\t\t\t\t\"{marker}\"\n\t\t\t\t\t{{\n\t\t\t\t\t}}\n\t\t\t\t}}\n" +
                $"\t\t\t\t\"ConnectCache\"\n\t\t\t\t{{\n\t\t\t\t\t\"{marker}\"\n\t\t\t\t\t\"0\"\n\t\t\t\t}}\n\t\t\t}}\n\t\t}}\n\t}}\n}}\n");
        string? savedHome = Environment.GetEnvironmentVariable("HOME");
        int before = Cli.Calls.Count;
        try
        {
            Environment.SetEnvironmentVariable("HOME", home);
            await SteamDownload("author.plain", "ok");
            var call = SteamCalls(log)[0];
            Cli.Check(call.Contains("  +login anonymous\n") && !call.Contains("<account:"), "Workshop downloads anonymously although a Steam account is configured in the home directory", call);
        }
        finally { Environment.SetEnvironmentVariable("HOME", savedHome); }
        string output = string.Join('\n', Cli.Calls.Skip(before).SelectMany(c => new[] { c.Stdout, c.Stderr }));
        Cli.Check(output.Length > 0 && !output.Contains(marker) && !File.ReadAllText(log).Contains(marker) &&
            !Stand.Text(".rwh/state/mods.json").Contains(marker), "the configured account name appears in no output, log or stand file");
    }
}
