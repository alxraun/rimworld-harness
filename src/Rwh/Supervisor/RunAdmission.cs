// parents: @.frostline/graph/m-run-admission.xml
using Rwh.Mods;
using Rwh.Sandbox;

namespace Rwh.Supervisor;

enum GraphicsMode { Windowed, NoWindow, Headless }

static class RunAdmission
{
    // Inspect only switches that affect the launch contract. Forward the original argv unchanged.
    static GraphicsMode ValidateArguments(string[] args)
    {
        bool headless = args.Contains("-Headless", StringComparer.OrdinalIgnoreCase);
        bool hidden = args.Contains("-NoWindow", StringComparer.OrdinalIgnoreCase);
        var switches = args.Select(x => x.TrimStart('-').Split('=')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (headless && hidden || switches.Overlaps(["mod", "nofilelog", "savedatafolder"]))
            throw new Failure("INVALID_ARGUMENT", "Conflicting or reserved game argument");
        return headless ? GraphicsMode.Headless : hidden ? GraphicsMode.NoWindow : GraphicsMode.Windowed;
    }

    public static RunState Admit(Options options)
    {
        Workspace.Recover();
        var m=Configuration.Parse(File.ReadAllText(options.Config??"rwh.yaml"));
        var args=m.Game.Args.Concat(options.Args).ToArray();
        var graphics=ValidateArguments(args);
        if(!m.Profiles.ContainsKey(options.Selection.Profile))
            throw new Failure("PROFILE_NOT_FOUND",$"Unknown profile '{options.Selection.Profile}'.");
        GameInstallation.Verify(Workspace.Install,m.Game.Version);
        ModManager.Validate(m,options.Selection,options.SteamPath);
        Processes.Check();
        var state=new RunState {Run=(RunStore.Load()?.Run??0)+1,Manifest=m,Graphics=graphics,Args=args,Selection=options.Selection};
        state.GamePipe=OperatingSystem.IsWindows()?Windows.Pipe(state.Group):state.PipeDir+"/game/runtime";
        state.Step="preparing mods and hooks";
        return state;
    }
}
