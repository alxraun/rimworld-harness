// parents: @.frostline/graph/m-test-fixtures.xml, @.frostline/graph/m-fake-game.xml, @.frostline/graph/m-test-mod.xml
using System.Diagnostics;
using System.Reflection;

namespace Rwh.E2ETests;

internal sealed class TestArtifacts(string repository)
{
    readonly string configuration = typeof(TestArtifacts).Assembly
        .GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;

    async Task<string> Dotnet(string command, string project, params string[] options)
    {
        Console.WriteLine($"Preparing {project} ({configuration})");
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = repository,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            ArgumentList = { command, project, "-c", configuration, "-m:1", "--disable-build-servers" }
        };
        foreach (string option in options) start.ArgumentList.Add(option);
        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new IOException($"dotnet {command} {project} failed ({process.ExitCode})\n{output}");
        return output;
    }

    public async Task<string> Host()
    {
        // Request Build explicitly. Without a target MSBuild only evaluates properties.
        var output = await Dotnet("build", "src/Rwh", "-t:Build", "-getProperty:TargetDir");
        string directory = output.TrimEnd().Split('\n')[^1];
        if (!Path.IsPathFullyQualified(directory))
            throw new IOException($"MSBuild did not return an absolute host output path.\n{output}");
        return Path.Combine(directory, OperatingSystem.IsWindows() ? "rwh.exe" : "rwh");
    }

    public async Task<string> FakeGame()
    {
        string directory = Path.Combine(repository, ".work", "tests", "pub", configuration);
        await Dotnet("publish", "tests/Rwh.FakeGame", "-p:PublishSingleFile=false", "-o", directory);
        return Path.Combine(directory, Install.Executable);
    }

    public Task TestMod() => Dotnet("build", "tests/Rwh.TestMod");
}
