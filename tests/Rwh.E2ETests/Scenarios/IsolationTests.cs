// parents: @.frostline/graph/s-testing.xml, @.frostline/graph/s-supervisor.xml, @.frostline/graph/s-sandbox.xml, @.frostline/graph/ss-mod-sources.xml
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Rwh.E2ETests;

public static class IsolationTests
{
    static readonly string[] DisplayVars = ["DISPLAY", "WAYLAND_DISPLAY", "XAUTHORITY"];

    static bool MakeFifo(string path)
    {
        var start = new ProcessStartInfo("mkfifo") { UseShellExecute = false, RedirectStandardError = true };
        start.ArgumentList.Add(path);
        using var process = Process.Start(start)!;
        return process.WaitForExit(5000) && process.ExitCode == 0;
    }

    // scenario: isolation/special-files
// summary: a FIFO in a local mod or in the game source is refused with SOURCE_UNAVAILABLE and no game is launched
// requires: cli sandbox
// timeout: 60
// verifies: m-local-source.links, m-game-installation.copy, m-output.project-errors, m-run-lifecycle.prepare
    public static async Task IsolationSpecialFiles()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) { Cli.Skip("FIFO special files are exercised on Unix only"); return; }
        await Cli.InitStand();
        Stand.LocalMod("author.local", "mods/local");

        // A local mod containing a FIFO: the copy must refuse the whole mod, not hang.
        string fifo = Stand.At("mods/local/pipe");
        Cli.Check(MakeFifo(fifo), "mkfifo creates a FIFO inside the local mod source");
        Stand.Manifest(Stand.Yaml(mods: "  author.local:\n    path: mods/local\n", profiles: "  default: [author.local]\n"));
        var run = await Cli.Fail("SOURCE_UNAVAILABLE", "run");
        Cli.Equal("failed", run["state"]?.ToString(), "the refused attempt is a failed Run");
        Cli.Equal("SOURCE_UNAVAILABLE", run["runError"]?["code"]?.ToString(), "runError carries SOURCE_UNAVAILABLE");
        Cli.Check(run["run"]?.ToString() is { Length: > 0 } && run["log"]?.ToString() is { Length: > 0 },
            "the failed preparation reports its Run number and rwh.log", run);
        Cli.Check(!Stand.Exists(".rwh/runs/latest/args.json"), "the failed copy never launches a game", "no args.json", Stand.LatestDir);
        Cli.Check(!Stand.Exists(".rwh/game/RimWorld/Mods/author.local/pipe"), "the FIFO is not copied into working Mods", "no FIFO in working Mods");
        var status = await Cli.Call("status");
        Cli.Equal("SOURCE_UNAVAILABLE", status["runError"]?["code"]?.ToString(), "status runError is SOURCE_UNAVAILABLE");
        Cli.Check(status.ContainsKey("exitCode") && status["exitCode"] == null, "exitCode is null when the game never ran");
        Cli.Check(Stand.Exists(".rwh/game/RimWorld/Version.txt"), "the working installation is intact after the refusal", "installation intact", Stand.SnapshotDirectory(Stand.At(".rwh/game")));
        File.Delete(fifo);

        string fakeInstall = Install.Build(Path.Combine(Cli.Install, Install.Executable), Stand.ScenarioAt("install-fifo"));
        string installFifo = Path.Combine(fakeInstall, "Data", "pipe");
        Cli.Check(MakeFifo(installFifo), "mkfifo creates a FIFO inside the game source installation");
        await Cli.Fail("SOURCE_UNAVAILABLE", "init", "--game-path", fakeInstall);
        Cli.Check(Stand.Exists(".rwh/game/RimWorld/Version.txt"), "the working installation is preserved after the refused init", "installation intact", Stand.SnapshotDirectory(Stand.At(".rwh/game")));
        Cli.Check(!Stand.Exists(".rwh/game/RimWorld/Data/pipe"), "the FIFO is not copied into the working installation", "no FIFO in the working installation");
        File.Delete(installFifo);
        var healthy = await Cli.Call("init", "--game-path", fakeInstall);
        Cli.Check(healthy["changed"] is JsonArray { Count: > 0 }, "after removing the FIFO init succeeds and reports the source change", healthy);
    }

    // ------------------------------------------------------------------ -Headless hides display variables
    // scenario: isolation/headless-env
// summary: -Headless on Linux passes no DISPLAY, WAYLAND_DISPLAY or XAUTHORITY to the game
// requires: cli sandbox
// timeout: 60
// verifies: s-sandbox.environment, m-linux-sandbox.mounts, m-readiness.rendering
    public static async Task IsolationHeadlessEnv()
    {
        if (!OperatingSystem.IsLinux()) { Cli.Skip("the display environment sanitization is verified on Linux"); return; }
        await Cli.InitStand();
        // The default manifest runs the stand-in with -Headless: no display is needed.
        Stand.Manifest(Stand.Yaml());
        string xdg = Stand.ScenarioAt("xdg");
        var saved = DisplayVars.ToDictionary(v => v, Environment.GetEnvironmentVariable);
        Environment.SetEnvironmentVariable("DISPLAY", ":97");
        Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", "rwh-headless-check");
        Environment.SetEnvironmentVariable("XAUTHORITY", Path.Combine(xdg, "xauthority"));
        try
        {
            var run = await Cli.Call("run", "--", "delay=0");
            Cli.Equal("true", run["ready"]?.ToJsonString(), "the headless Run becomes ready despite host display variables");
            string[] env = Stand.Args()["env"]!.AsArray().Select(e => (string)e!).ToArray();
            foreach (string variable in DisplayVars)
                Cli.Check(!env.Contains(variable), $"-Headless does not pass {variable} to the game environment", "absent", string.Join(",", env));
            Cli.Check(env.Contains("RWH_DIRECTORY") && env.Contains("RWH_TOKEN"), "the game channel variables are still passed", "RWH_DIRECTORY and RWH_TOKEN present", string.Join(",", env.Where(e => e.StartsWith("RWH_", StringComparison.Ordinal))));
            await Cli.Call("stop");
        }
        finally { foreach (var (name, value) in saved) Environment.SetEnvironmentVariable(name, value); }
    }
}
