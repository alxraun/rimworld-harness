// parents: @.frostline/graph/m-test-fixtures.xml, @.frostline/graph/m-fake-game.xml, @.frostline/graph/m-test-mod.xml
using System.Diagnostics;
using System.Reflection;

namespace Rwh.E2ETests;

internal static class TestArtifacts
{
    public static async Task<(string? Host, string? FakeGame)> Prepare(
        string repository, string? host, string? fakeGame, bool needFake, bool needGame)
    {
        if (host != null && !File.Exists(host)) throw new IOException($"rwh binary not found: {host}");
        if (needFake && fakeGame != null && !File.Exists(fakeGame))
            throw new IOException($"FakeGame binary not found: {fakeGame}");

        bool buildHost = host == null && (needFake || needGame);
        bool buildFake = fakeGame == null && needFake;
        if (!buildHost && !buildFake && !needGame) return (host, fakeGame);

        var configuration = typeof(TestArtifacts).Assembly
            .GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        var manifest = Path.Combine(repository, ".work", "tests", $"artifacts-{Guid.NewGuid():N}.txt");
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = repository,
            UseShellExecute = false,
            ArgumentList =
            {
                "msbuild", "-restore", "MSBuild/Rwh.TestArtifacts.proj", "-nologo", "-v:quiet", "-m:1", "-nr:false",
                $"-p:Configuration={configuration}", $"-p:ManifestPath={manifest}",
                $"-p:NeedHost={buildHost}", $"-p:NeedFakeGame={buildFake}", $"-p:NeedTestMod={needGame}"
            }
        };

        Console.WriteLine($"Preparing test artifacts ({configuration})");
        try
        {
            using var process = Process.Start(start)!;
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new IOException($"MSBuild failed ({process.ExitCode})");

            var lines = await File.ReadAllLinesAsync(manifest);
            string Artifact(string name)
            {
                var line = lines.FirstOrDefault(l => l.StartsWith(name + "=", StringComparison.Ordinal));
                var path = line?[(name.Length + 1)..];
                if (!File.Exists(path)) throw new IOException($"Missing {name} artifact: {path}");
                return path;
            }

            if (needGame) Artifact("TestMod");
            return (buildHost ? Artifact("Host") : host, buildFake ? Artifact("FakeGame") : fakeGame);
        }
        finally
        {
            File.Delete(manifest);
        }
    }
}
