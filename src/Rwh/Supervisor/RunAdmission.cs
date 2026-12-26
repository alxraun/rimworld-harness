// parents: @.frostline/graph/m-run-lifecycle.xml, @.frostline/graph/m-recovery.xml, @.frostline/graph/m-game-process.xml, @.frostline/graph/m-run-state.xml
using Rwh.Mods;
using Rwh.Sandbox;

namespace Rwh.Supervisor;

static class RunAdmission
{
    public static RunState Admit(Options options)
    {
        Workspace.Recover();
        var m=Configuration.Parse(File.ReadAllText(options.Config??"rwh.yaml"));
        var args=m.Game.Args.Concat(options.Args).ToArray();
        var switches=args.Select(x=>x.TrimStart('-').Split('=')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(switches.Contains("NoWindow")&&switches.Contains("Headless") ||
            switches.Overlaps(["mod","nofilelog","savedatafolder"]))
            throw new Failure("INVALID_ARGUMENT","Conflicting or reserved game argument");
        if(!m.Profiles.ContainsKey(options.Selection.Profile))
            throw new Failure("PROFILE_NOT_FOUND",$"Unknown profile '{options.Selection.Profile}'.");
        GameInstallation.Verify(Workspace.Install,m.Game.Version);
        ModManager.Validate(m,options.Selection,options.SteamPath);
        Processes.Check();
        var state=new RunState {Run=(RunStore.Load()?.Run??0)+1,Manifest=m,Args=args,Selection=options.Selection};
        state.GamePipe=OperatingSystem.IsWindows()?Windows.Pipe(state.Group):state.PipeDir+"/game/runtime";
        state.Step="preparing mods and hooks";
        return state;
    }
}
